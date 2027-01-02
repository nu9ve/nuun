//! Python `integrations.capabilities` (with `clipper.executable`/`invoke`/`dependencies` and `retitle.producer`):
//! which optional consumers are installed, by asking them. Failure stays local to each one.
//!
//! The catalog settings are read first ([`Integrations::read`]), so the two executables can then run on their own
//! threads, at the same time, and in parallel with the rest of `snapshot`: Python runs them one after the other.
//! Difference on purpose: Python records `clipper-known` when it finds the executable; this engine opens the
//! catalog read only and leaves that write to Python, but answers `known` as Python would right after it.

use crate::catalog::Catalog;
use nu9ve_json::{Error, Result, require};
use serde_json::{Value, json};
#[cfg(unix)]
use std::io::{Read, Write};
use std::path::{Path, PathBuf};
#[cfg(unix)]
use std::process::{Command, Stdio};
use std::time::Duration;
#[cfg(unix)]
use std::time::Instant;

/// retitle.py `CAPABILITY`.
pub const STALKER_CAPABILITY: &str = "stalker-coordinated-retitle/1";
pub(crate) const CLIPPER_CAPABILITY: &str = "media-release-lock/1";
/// integrations.py: both consumers are asked with `timeout=3`.
#[cfg(not(test))]
const TIMEOUT: Duration = Duration::from_secs(3);
/// The tests look at the answer, not at how busy the machine is; the limit has its own test.
#[cfg(test)]
const TIMEOUT: Duration = Duration::from_secs(60);
/// Where the producer finds the locks it inherited, the editor's and the catalog's (stalker-retitle-v1).
const LOCKS_VARIABLE: &str = "NUUN_RETITLE_LOCK_FDS";

/// A lock nüün holds, which only the producer inherits.
#[cfg(unix)]
pub(crate) type Lock<'a> = std::os::fd::BorrowedFd<'a>;
#[cfg(windows)]
pub(crate) type Lock<'a> = std::os::windows::io::BorrowedHandle<'a>;

fn truthy(value: &Option<Value>) -> bool {
    match value {
        None | Some(Value::Null) => false,
        Some(Value::Bool(b)) => *b,
        Some(Value::String(s)) => !s.is_empty(),
        Some(Value::Number(n)) => n.as_f64() != Some(0.0),
        Some(Value::Array(a)) => !a.is_empty(),
        Some(Value::Object(o)) => !o.is_empty(),
    }
}

/// The catalog settings both discoveries need, read before any thread starts.
#[derive(Clone, Debug)]
pub struct Integrations {
    clipper_configured: String,
    clipper_known: bool,
    /// `CLIPPER_PROJECTS_ROOT` or `~/Downloads/clipper-projects`: its queue files also mean Clipper was used.
    pub(crate) clipper_base: PathBuf,
    stalker: Option<Value>,
}

impl Integrations {
    pub fn read(catalog: &Catalog) -> Result<Self> {
        let configured = catalog.get("clipper-executable")?;
        let clipper_known = truthy(&catalog.get("clipper-known")?) || truthy(&configured);
        Ok(Self {
            clipper_configured: configured
                .as_ref()
                .and_then(Value::as_str)
                .unwrap_or_default()
                .to_owned(),
            clipper_known,
            clipper_base: std::env::var_os("CLIPPER_PROJECTS_ROOT")
                .filter(|v| !v.is_empty())
                .map(PathBuf::from)
                .or_else(|| home().map(|h| h.join("Downloads/clipper-projects")))
                .unwrap_or_default(),
            stalker: catalog.get("stalker-executable")?,
        })
    }

    /// A configured Clipper and projects folder, without devyat (fixture tests).
    #[cfg(all(test, unix))]
    pub(crate) fn fixture(clipper: &str, base: PathBuf) -> Self {
        Self {
            clipper_configured: clipper.into(),
            clipper_known: true,
            clipper_base: base,
            stalker: None,
        }
    }

    /// Integrations that find nothing and start nothing, for tests of the reads that include them.
    #[cfg(test)]
    pub(crate) fn isolated() -> Self {
        Self {
            clipper_configured: "/nonexistent/clipper".into(),
            clipper_known: false,
            clipper_base: PathBuf::from("/nonexistent/clipper-projects"),
            stalker: None,
        }
    }

    /// Python `capabilities(catalog)`: Clipper and devyat asked at the same time.
    pub fn capabilities(&self) -> Value {
        let (clipper, stalker) = std::thread::scope(|scope| {
            let stalker = scope.spawn(|| self.stalker());
            let clipper = self.clipper();
            (
                clipper,
                stalker
                    .join()
                    .unwrap_or_else(|_| failed("stalker panicked")),
            )
        });
        json!({"clipper": clipper, "stalker": stalker})
    }

    fn clipper(&self) -> Value {
        match self.dependencies() {
            Ok((data, found)) => {
                let capabilities = data.get("capabilities").cloned().unwrap_or(json!([]));
                let available = data["integration"] != "never_configured"
                    && contains(&capabilities, CLIPPER_CAPABILITY);
                // Python sets `clipper-known` as soon as it finds the executable, then reads it back.
                json!({"available": available, "capabilities": capabilities,
                       "known": self.clipper_known || found})
            }
            Err(error) => failed(&error.message),
        }
    }

    /// Python `clipper.executable`: the configured path, else the usual places; absolute, an executable file.
    pub(crate) fn clipper_executable(&self) -> Result<String> {
        let candidates: Vec<Option<String>> = if self.clipper_configured.is_empty() {
            vec![
                which("clipper"),
                home().map(|h| h.join(".local/bin/clipper").display().to_string()),
                Some("/opt/homebrew/bin/clipper".into()),
            ]
        } else {
            vec![Some(self.clipper_configured.clone())]
        };
        candidates
            .into_iter()
            .flatten()
            .find(|p| {
                let path = Path::new(p);
                path.is_absolute() && executable(path) && path.is_file()
            })
            .ok_or_else(|| {
                Error::new(
                    "clipper_unavailable",
                    "Configura el ejecutable de Clipper en Ajustes → Capturas antes de liberar espacio",
                )
            })
    }

    /// Python `clipper.dependencies(timeout=3)`, and whether the executable was found (Python then records it).
    fn dependencies(&self) -> Result<(Value, bool)> {
        self.dependencies_within(TIMEOUT)
    }

    /// Python `clipper.dependencies(catalog, timeout)`: Clipper's linked-library report, and whether its executable
    /// was found. `inspect` waits up to 120 s, as Python.
    pub(crate) fn dependencies_within(&self, timeout: Duration) -> Result<(Value, bool)> {
        self.clipper_dependencies(timeout, None)
    }

    pub(crate) fn clipper_dependencies(
        &self,
        timeout: Duration,
        token: Option<&str>,
    ) -> Result<(Value, bool)> {
        let command = match self.clipper_executable() {
            Ok(command) => command,
            Err(error) => {
                let base = &self.clipper_base;
                let known = self.clipper_known
                    || base.join(".linked-projects.json").exists()
                    || base.join(".export-queue/queue.json").exists();
                if !known {
                    // Only executable absence, never a failed/invalid installed consumer.
                    return Ok((
                        json!({"schema": "clipper-library-deps/1", "capabilities": [], "projects": [],
                               "offline_projects": [], "integration": "never_configured"}),
                        false,
                    ));
                }
                return Err(error);
            }
        };
        let data = invoke_clipper(&command, &["deps"], timeout, token)?;
        validate_dependencies(&data)?;
        Ok((data, true))
    }

    /// Python `retitle.producer(catalog, 'capabilities', {}, timeout=3)`.
    fn stalker(&self) -> Value {
        match self.stalker_capabilities() {
            Ok(data) => {
                let capabilities = data.get("capabilities").cloned().unwrap_or(json!([]));
                let available = data["schema"] == "stalker-capabilities/1"
                    && contains(&capabilities, STALKER_CAPABILITY);
                json!({"available": available, "capabilities": capabilities})
            }
            Err(error) => failed(&error.message),
        }
    }

    /// The configured engine is the one of Stalker and is gone: devyat took its place on 2026-12-28.
    fn is_moved(&self) -> bool {
        self.stalker
            .as_ref()
            .and_then(Value::as_str)
            .map(Path::new)
            .is_some_and(|path| {
                path.file_name().is_some_and(|name| {
                    name == "stalker-session" || name.eq_ignore_ascii_case("stalker-engine.exe")
                }) && !path.exists()
            })
    }

    fn stalker_capabilities(&self) -> Result<Value> {
        self.stalker_command("capabilities", &json!({}), TIMEOUT, "", &[])
    }

    /// The devyat configured in Ajustes or the installed one: the registry says where its engine is
    /// (nu9ve-registry-v1 §10), so nobody has to write the path of a package that every update moves. One that is
    /// configured and is not there is an error to see, not a reason to use another, except the path the app had
    /// while it was called Stalker.
    fn stalker_executable(&self) -> Result<String> {
        if !truthy(&self.stalker) || self.is_moved() {
            return installed_stalker();
        }
        self.stalker
            .as_ref()
            .and_then(Value::as_str)
            .filter(|p| Path::new(p).is_absolute() && executable(Path::new(p)))
            .map(str::to_owned)
            .ok_or_else(|| {
                Error::new(
                    "stalker_upgrade_required",
                    format!(
                        "Configure stalker_executable implementing {STALKER_CAPABILITY}; archived:false is insufficient. See docs/contracts/stalker-retitle-v1.md"
                    ),
                )
            })
    }

    pub(crate) fn stalker_command(
        &self,
        action: &str,
        request: &Value,
        timeout: Duration,
        token: &str,
        locks: &[Lock<'_>],
    ) -> Result<Value> {
        let path = self.stalker_executable()?;
        let argv = [path.as_str(), "nuun-retitle", action, "--json"];
        // `run_inheriting` says which locks they are, when there are any.
        let env = [(LOCKS_VARIABLE, ""), ("CLIPPER_MEDIA_RELEASE_TOKEN", token)];
        let output = run_inheriting(
            &argv,
            Some(&nu9ve_json::canonical(request)),
            &env,
            timeout,
            locks,
        )
        .map_err(|m| {
            Error::new(
                "stalker_failed",
                format!("devyat unavailable; recover with the same operation_id: {m}"),
            )
        })?;
        if !output.success || output.stdout.len() > 1024 * 1024 {
            let stderr: String = String::from_utf8_lossy(&output.stderr)
                .chars()
                .take(2000)
                .collect();
            return Err(Error::new(
                if action == "capabilities" {
                    "stalker_upgrade_required"
                } else {
                    "stalker_failed"
                },
                format!(
                    "devyat must implement {STALKER_CAPABILITY} (docs/contracts/stalker-retitle-v1.md); retry the same operation_id to reconcile: {stderr}"
                ),
            ));
        }
        let data: Value = serde_json::from_slice(&output.stdout).map_err(|e| {
            Error::new(
                "stalker_failed",
                format!("devyat unavailable; recover with the same operation_id: {e}"),
            )
        })?;
        require(
            data.is_object(),
            "stalker_invalid",
            "Invalid devyat response",
        )?;
        Ok(data)
    }
}

/// Python `capabilities(catalog)` for the `integration_capabilities` method.
pub fn capabilities(catalog: &Catalog) -> Result<Value> {
    Ok(Integrations::read(catalog)?.capabilities())
}

fn failed(message: &str) -> Value {
    json!({"available": false, "error": message})
}

fn contains(list: &Value, wanted: &str) -> bool {
    match list {
        Value::Array(items) => items.iter().any(|v| v == wanted),
        Value::String(text) => text.contains(wanted),
        _ => false,
    }
}

/// clipper.py `dependencies`: missing fields must never turn an unknown dependency into an unused path.
fn validate_dependencies(data: &Value) -> Result<()> {
    require(
        data["schema"] == "clipper-library-deps/1"
            && data["projects"].is_array()
            && data["offline_projects"].is_array(),
        "clipper_invalid",
        "Unsupported Clipper dependencies",
    )?;
    for project in data["projects"].as_array().into_iter().flatten() {
        require(
            project["clipper_root"].is_string()
                && project["assets"].is_array()
                && project["relinks"].is_array(),
            "clipper_invalid",
            "Incomplete Clipper project dependencies",
        )?;
        for asset in project["assets"].as_array().into_iter().flatten() {
            let path = asset["path"].as_str().unwrap_or_default();
            require(
                !path.is_empty()
                    && Path::new(path).is_absolute()
                    && asset["in_use"].is_boolean()
                    && asset["queued_exports"].is_array()
                    && asset["items"].is_array()
                    && asset["asset_id"].is_string(),
                "clipper_invalid",
                "Incomplete Clipper asset dependencies",
            )?;
        }
    }
    Ok(())
}

fn home() -> Option<PathBuf> {
    crate::catalog::user_home()
}

/// The engine of the installed devyat, checked as registry §10.4 says (inside its app, which only the person or the
/// system can write, and signed by who the record says). A QA run sees only an explicit `NU9VE_INSTALLED_DIR`, and
/// the tests none: they must never start the person's devyat.
fn installed_stalker() -> Result<String> {
    use nu9ve_ipc::installed;
    let is_allowed = !cfg!(test)
        && (!crate::link::is_isolated() || std::env::var_os(installed::ENV_DIR).is_some());
    let folder = installed::default_dir().filter(|_| is_allowed);
    engine_of_stalker(folder.as_deref())
}

fn engine_of_stalker(installed: Option<&Path>) -> Result<String> {
    use nu9ve_ipc::installed::{Found, Missing, find};
    // Never with a path (registry §10.5).
    let missing = |why: String| Error::new("stalker_upgrade_required", why);
    // Its record has the name of the app; one from before 2026-12-28 has the old one.
    let found = crate::capture_names::PRODUCERS
        .iter()
        .map(|app| find(None, installed, app, None))
        .find(|found| !matches!(found, Err(Missing::NotInstalled)))
        .unwrap_or(Err(Missing::NotInstalled));
    match found {
        Ok(Found::Installed(launch)) => launch
            .program
            .to_str()
            .map(str::to_owned)
            .ok_or_else(|| missing("La ruta del motor de devyat no es Unicode".into())),
        // `find` only answers with an open engine when it is given their folder.
        Ok(Found::Live(_)) | Err(Missing::NotInstalled) => Err(missing(format!(
            "devyat no está instalada, o no se ha abierto desde que se instaló; hace falta una con {STALKER_CAPABILITY}"
        ))),
        Err(Missing::Rejected(reason) | Missing::Invalid(reason)) => Err(missing(format!(
            "devyat está instalada, pero su motor no pasó la comprobación ({reason})"
        ))),
    }
}

/// `shutil.which`: the first executable file named `name` on PATH.
fn which(name: &str) -> Option<String> {
    let path = std::env::var_os("PATH")?;
    std::env::split_paths(&path)
        .map(|dir| dir.join(name))
        .find(|candidate| candidate.is_file() && executable(candidate))
        .map(|p| p.display().to_string())
}

#[cfg(unix)]
fn executable(path: &Path) -> bool {
    use std::os::unix::fs::PermissionsExt;
    std::fs::metadata(path).is_ok_and(|m| m.permissions().mode() & 0o111 != 0)
}

#[cfg(not(unix))]
fn executable(path: &Path) -> bool {
    path.is_file()
}

struct Output {
    success: bool,
    stdout: Vec<u8>,
    stderr: Vec<u8>,
}

pub(crate) fn invoke_clipper(
    command: &str,
    args: &[&str],
    timeout: Duration,
    token: Option<&str>,
) -> Result<Value> {
    let mut argv = vec![command, "library"];
    argv.extend_from_slice(args);
    argv.push("--json");
    let unavailable = |message| {
        Error::new(
            "clipper_unavailable",
            format!("No se pudo consultar Clipper: {message}"),
        )
    };
    let env: Vec<_> = token
        .into_iter()
        .map(|value| ("CLIPPER_MEDIA_RELEASE_TOKEN", value))
        .collect();
    let output = run(&argv, None, &env, timeout).map_err(unavailable)?;
    require(
        output.success,
        "clipper_failed",
        "Clipper no pudo comprobar/actualizar sus dependencias; no se libera el origen",
    )?;
    require(
        output.stdout.len() <= 16 * 1024 * 1024,
        "clipper_invalid",
        "Clipper response too large",
    )?;
    serde_json::from_slice(&output.stdout).map_err(|error| unavailable(error.to_string()))
}

/// `subprocess.run(argv, input=…, capture_output=True, timeout=…)`; on timeout the child is killed, and the error
/// reads like Python's `TimeoutExpired`.
fn run(
    argv: &[&str],
    input: Option<&[u8]>,
    env: &[(&str, &str)],
    timeout: Duration,
) -> std::result::Result<Output, String> {
    run_inheriting(argv, input, env, timeout, &[])
}

/// The words of Python's `TimeoutExpired`.
fn timed_out(argv: &[&str], timeout: Duration) -> String {
    let shown: Vec<String> = argv.iter().map(|a| format!("'{a}'")).collect();
    format!(
        "Command '[{}]' timed out after {} seconds",
        shown.join(", "),
        timeout.as_secs()
    )
}

/// The same on Windows, where `Command` cannot say which handles a child inherits (child_windows.rs).
#[cfg(windows)]
fn run_inheriting(
    argv: &[&str],
    input: Option<&[u8]>,
    env: &[(&str, &str)],
    timeout: Duration,
    locks: &[Lock<'_>],
) -> std::result::Result<Output, String> {
    use crate::child_windows::{Failure, run};
    let program = Path::new(argv[0]);
    match run(
        program,
        &argv[1..],
        input,
        env,
        timeout,
        LOCKS_VARIABLE,
        locks,
    ) {
        Ok(ended) => Ok(Output {
            success: ended.success,
            stdout: ended.stdout,
            stderr: ended.stderr,
        }),
        Err(Failure::TimedOut) => Err(timed_out(argv, timeout)),
        Err(Failure::Io(error)) => Err(error.to_string()),
    }
}

#[cfg(unix)]
fn run_inheriting(
    argv: &[&str],
    input: Option<&[u8]>,
    env: &[(&str, &str)],
    timeout: Duration,
    locks: &[Lock<'_>],
) -> std::result::Result<Output, String> {
    let mut command = Command::new(argv[0]);
    command
        .args(&argv[1..])
        .stdin(if input.is_some() {
            Stdio::piped()
        } else {
            Stdio::null()
        })
        .stdout(Stdio::piped())
        .stderr(Stdio::piped());
    for (key, value) in env {
        command.env(key, value);
    }
    if !locks.is_empty() {
        use std::os::fd::AsRawFd;
        use std::os::unix::process::CommandExt;
        let descriptors: Vec<i32> = locks.iter().map(AsRawFd::as_raw_fd).collect();
        let values: Vec<String> = descriptors.iter().map(i32::to_string).collect();
        command.env(LOCKS_VARIABLE, values.join(","));
        // Only the producer child inherits these descriptors. In particular, unrelated concurrent
        // spawns cannot keep the writer or Clipper lock open after the coordinator dies.
        unsafe {
            command.pre_exec(move || {
                for fd in &descriptors {
                    if libc::fcntl(*fd, libc::F_SETFD, 0) < 0 {
                        return Err(std::io::Error::last_os_error());
                    }
                }
                Ok(())
            });
        }
    }
    let mut child = command.spawn().map_err(|e| e.to_string())?;
    if let (Some(bytes), Some(mut stdin)) = (input, child.stdin.take()) {
        let _ = stdin.write_all(bytes);
    }
    let mut stdout = child.stdout.take();
    let mut stderr = child.stderr.take();
    let out_reader = std::thread::spawn(move || {
        let mut buffer = Vec::new();
        if let Some(s) = stdout.as_mut() {
            let _ = s.read_to_end(&mut buffer);
        }
        buffer
    });
    let err_reader = std::thread::spawn(move || {
        let mut buffer = Vec::new();
        if let Some(s) = stderr.as_mut() {
            let _ = s.read_to_end(&mut buffer);
        }
        buffer
    });
    let started = Instant::now();
    let status = loop {
        match child.try_wait().map_err(|e| e.to_string())? {
            Some(status) => break status,
            None if started.elapsed() >= timeout => {
                let _ = child.kill();
                let _ = child.wait();
                return Err(timed_out(argv, timeout));
            }
            None => std::thread::sleep(Duration::from_millis(5)),
        }
    };
    Ok(Output {
        success: status.success(),
        stdout: out_reader.join().unwrap_or_default(),
        stderr: err_reader.join().unwrap_or_default(),
    })
}

#[cfg(all(test, unix))]
mod tests {
    use super::*;
    use std::os::unix::fs::PermissionsExt;

    fn script(dir: &Path, name: &str, body: &str) -> String {
        let path = dir.join(name);
        std::fs::write(&path, format!("#!/bin/sh\n{body}\n")).unwrap();
        std::fs::set_permissions(&path, std::fs::Permissions::from_mode(0o755)).unwrap();
        path.display().to_string()
    }

    fn with(clipper: &str, known: bool, stalker: Option<&str>) -> Integrations {
        Integrations {
            clipper_configured: clipper.into(),
            clipper_known: known,
            clipper_base: PathBuf::from("/nonexistent/clipper-projects"),
            stalker: stalker.map(|s| json!(s)),
        }
    }

    #[test]
    fn both_consumers_answer_like_python() {
        let dir = tempfile::tempdir().unwrap();
        let clipper = script(
            dir.path(),
            "clipper",
            r#"echo '{"schema":"clipper-library-deps/1","capabilities":["media-release-lock/1"],"projects":[{"clipper_root":"/x","assets":[{"path":"/a.mov","in_use":true,"queued_exports":[],"items":[],"asset_id":"a"}],"relinks":[]}],"offline_projects":[]}'"#,
        );
        let stalker = script(
            dir.path(),
            "stalker",
            r#"read input; [ "$input" = "{}" ] && echo '{"schema":"stalker-capabilities/1","capabilities":["stalker-coordinated-retitle/1"]}'"#,
        );
        let found = with(&clipper, false, Some(&stalker)).capabilities();
        assert_eq!(
            found,
            json!({"clipper": {"available": true, "capabilities": ["media-release-lock/1"], "known": true},
                   "stalker": {"available": true, "capabilities": ["stalker-coordinated-retitle/1"]}})
        );
    }

    #[test]
    fn failures_stay_local_and_carry_pythons_messages() {
        let dir = tempfile::tempdir().unwrap();
        let broken = script(dir.path(), "clipper", "exit 3");
        let invalid = script(dir.path(), "stalker", "echo '[1]'");
        let found = with(&broken, true, Some(&invalid)).capabilities();
        assert_eq!(found["clipper"]["available"], false);
        assert_eq!(
            found["clipper"]["error"],
            "Clipper no pudo comprobar/actualizar sus dependencias; no se libera el origen"
        );
        assert_eq!(found["stalker"]["error"], "Invalid devyat response");
        let unset = with("", true, None).capabilities();
        assert!(
            unset["stalker"]["error"]
                .as_str()
                .unwrap()
                .starts_with("devyat no está instalada")
        );
    }

    #[test]
    fn an_absent_clipper_never_configured_is_not_an_error() {
        let dir = tempfile::tempdir().unwrap();
        let missing = dir.path().join("none").display().to_string();
        let found = with(&missing, false, None).dependencies().unwrap();
        assert_eq!(found.0["integration"], "never_configured");
        assert_eq!(
            with(&missing, true, None).dependencies().unwrap_err().code,
            "clipper_unavailable"
        );
    }

    #[test]
    fn a_slow_consumer_is_stopped_at_the_timeout() {
        let dir = tempfile::tempdir().unwrap();
        let slow = script(dir.path(), "slow", "sleep 5");
        let started = Instant::now();
        let error = run(&[&slow, "x"], None, &[], Duration::from_millis(200))
            .err()
            .unwrap();
        assert!(started.elapsed() < Duration::from_secs(2));
        assert!(error.contains("timed out after 0 seconds"), "{error}");
    }
}

#[cfg(test)]
mod installed_tests {
    use super::*;
    use nu9ve_ipc::installed::{Installed, Serve, publish};

    fn record(folder: &Path, app: &str, bundle: &Path) {
        std::fs::create_dir_all(bundle).unwrap();
        let program = bundle.join("engine.exe");
        std::fs::write(&program, b"").unwrap();
        #[cfg(unix)]
        {
            use std::os::unix::fs::PermissionsExt;
            std::fs::set_permissions(&program, std::fs::Permissions::from_mode(0o755)).unwrap();
        }
        let record = Installed {
            app: app.into(),
            app_version: "1.2.3".into(),
            bundle: bundle.into(),
            engine: "engine.exe".into(),
            serve: Serve::Lines,
            profile_arg: false,
            team_id: None,
            written_at: "2026-12-28T00:00:00Z".into(),
        };
        publish(folder, &record).unwrap();
    }

    #[test]
    fn devyat_goes_before_the_stalker_it_was() {
        let root = tempfile::tempdir().unwrap();
        let root = root.path().canonicalize().unwrap();
        let folder = root.join("installed");
        assert!(engine_of_stalker(Some(&folder)).is_err());
        record(&folder, "stalker", &root.join("old"));
        assert!(engine_of_stalker(Some(&folder)).unwrap().contains("old"));
        record(&folder, "devyat", &root.join("new"));
        assert!(engine_of_stalker(Some(&folder)).unwrap().contains("new"));
    }

    #[test]
    fn only_the_path_of_stalker_may_be_gone() {
        let root = tempfile::tempdir().unwrap();
        let with = |name: &str| Integrations {
            stalker: Some(json!(root.path().join(name))),
            ..Integrations::isolated()
        };
        assert!(with("stalker-session").is_moved() && with("Stalker-Engine.exe").is_moved());
        assert!(!with("other").is_moved() && !with("devyat-session").is_moved());
        std::fs::write(root.path().join("stalker-session"), b"").unwrap();
        assert!(!with("stalker-session").is_moved());
        assert!(!Integrations::isolated().is_moved());
    }
}

#[cfg(all(test, windows))]
mod windows_tests {
    use super::*;
    use nu9ve_ipc::installed::{Installed, Serve, publish};

    #[test]
    fn the_installed_stalker_is_found_by_its_record_and_checked() {
        let root = tempfile::tempdir().unwrap();
        let folder = root.path().join("installed");
        let app = root.path().join("app");
        std::fs::create_dir_all(&app).unwrap();
        let why = || {
            let error = engine_of_stalker(Some(&folder)).unwrap_err();
            assert_eq!(error.code, "stalker_upgrade_required");
            assert!(!error.message.contains(":\\"), "{}", error.message);
            error.message
        };
        assert!(why().contains("no está instalada"));
        let record = Installed {
            app: "stalker".into(),
            app_version: "1.2.3".into(),
            bundle: app.clone(),
            engine: "stalker-engine.exe".into(),
            serve: Serve::Lines,
            profile_arg: false,
            team_id: None,
            written_at: "2026-12-26T00:00:00Z".into(),
        };
        publish(&folder, &record).unwrap();
        assert!(why().contains("engine_missing"));
        std::fs::write(app.join("stalker-engine.exe"), b"").unwrap();
        let found = engine_of_stalker(Some(&folder)).unwrap();
        assert!(found.ends_with("stalker-engine.exe") && !found.starts_with(r"\\?\"));
        assert!(Path::new(&found).is_file());
        assert!(engine_of_stalker(None).is_err());
    }

    /// The one in Ajustes wins, also when it is not there: another is never used in its place.
    #[test]
    fn a_configured_stalker_is_the_only_one_asked() {
        let dir = tempfile::tempdir().unwrap();
        let program = dir.path().join("stalker.cmd");
        std::fs::write(
            &program,
            "@echo {\"schema\":\"stalker-capabilities/1\",\"capabilities\":[\"stalker-coordinated-retitle/1\"]}\r\n",
        )
        .unwrap();
        let with = |stalker: &Path| Integrations {
            stalker: Some(json!(stalker)),
            ..Integrations::isolated()
        };
        assert_eq!(with(&program).stalker()["available"], true);
        let gone = with(&dir.path().join("none.exe")).stalker();
        assert!(
            gone["error"]
                .as_str()
                .unwrap()
                .starts_with("Configure stalker_executable")
        );
    }
}
