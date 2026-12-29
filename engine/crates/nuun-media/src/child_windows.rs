//! One short-lived child on Windows, for the consumers nüün asks (integrations.rs): it inherits its three standard
//! handles and the locks it is given, and nothing else; it has a deadline; and its whole tree ends with it.
//!
//! `std::process::Command` cannot say which handles a child inherits: it gets every one that is inheritable at that
//! moment. Here the list goes in `PROC_THREAD_ATTRIBUTE_HANDLE_LIST`, and the originals are never inheritable: only the
//! duplicates made for this child are, and they are closed as soon as it starts. Another child that `std` starts in
//! that instant could receive a duplicate. It gains nothing: in Windows a file lock belongs to the process that took
//! it, not to the handle, and the readers below do not wait for a pipe that someone else keeps open.
//!
//! For the same reason a lock does not survive nüün: when it dies, Windows releases what it held, whoever inherited
//! the handle. So the child is in a job that ends with nüün, and none of its tree goes on without the locks.

use std::collections::BTreeMap;
use std::ffi::{OsStr, OsString};
use std::io::{self, Read, Write};
use std::os::windows::ffi::OsStrExt;
use std::os::windows::io::{AsHandle, AsRawHandle, BorrowedHandle, FromRawHandle, OwnedHandle};
use std::path::{Path, PathBuf};
use std::ptr::{null, null_mut};
use std::sync::mpsc::{Receiver, channel};
use std::sync::{Arc, Mutex, PoisonError};
use std::time::{Duration, Instant};
use windows_sys::Win32::Foundation::{
    DUPLICATE_SAME_ACCESS, DuplicateHandle, HANDLE, WAIT_OBJECT_0,
};
use windows_sys::Win32::System::JobObjects::{
    AssignProcessToJobObject, CreateJobObjectW, JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE,
    JOBOBJECT_BASIC_LIMIT_INFORMATION, JOBOBJECT_EXTENDED_LIMIT_INFORMATION,
    JobObjectExtendedLimitInformation, SetInformationJobObject,
};
use windows_sys::Win32::System::Threading::{
    CREATE_NO_WINDOW, CREATE_SUSPENDED, CREATE_UNICODE_ENVIRONMENT, CreateProcessW,
    DeleteProcThreadAttributeList, EXTENDED_STARTUPINFO_PRESENT, GetCurrentProcess,
    GetExitCodeProcess, InitializeProcThreadAttributeList, LPPROC_THREAD_ATTRIBUTE_LIST,
    PROC_THREAD_ATTRIBUTE_HANDLE_LIST, PROCESS_INFORMATION, ResumeThread, STARTF_USESTDHANDLES,
    STARTUPINFOEXW, STARTUPINFOW, TerminateProcess, UpdateProcThreadAttribute, WaitForSingleObject,
};

/// What is kept of each output. The rest is read and thrown away, so the child never blocks on a full pipe; a caller
/// that finds more than its own limit refuses the answer.
const MAX_OUTPUT: usize = 16 * 1024 * 1024 + 1;
const MAX_ERRORS: usize = 64 * 1024;
/// How long the readers have to reach the end of a pipe whose child, with its whole tree, is gone.
const DRAIN: Duration = Duration::from_secs(2);

/// How the child ended, with what it wrote.
pub(crate) struct Ended {
    pub(crate) success: bool,
    pub(crate) stdout: Vec<u8>,
    pub(crate) stderr: Vec<u8>,
}

/// Why there is no answer.
pub(crate) enum Failure {
    /// It did not end in time, and it was stopped with all its tree.
    TimedOut,
    Io(io::Error),
}

impl From<io::Error> for Failure {
    fn from(error: io::Error) -> Self {
        Self::Io(error)
    }
}

/// Runs `program` with `args` until it ends or `timeout` passes. `env` is added to this process's environment. The
/// child inherits `locks`, and with them `locks_variable` has their values, in order and separated by commas.
pub(crate) fn run(
    program: &Path,
    args: &[&str],
    input: Option<&[u8]>,
    env: &[(&str, &str)],
    timeout: Duration,
    locks_variable: &str,
    locks: &[BorrowedHandle<'_>],
) -> Result<Ended, Failure> {
    let deadline = Instant::now() + timeout;
    let (stdin, to_child) = io::pipe()?;
    let (from_child, stdout) = io::pipe()?;
    let (errors, stderr) = io::pipe()?;
    let child = {
        let standard = [
            inheritable(stdin.as_handle())?,
            inheritable(stdout.as_handle())?,
            inheritable(stderr.as_handle())?,
        ];
        let locks = locks
            .iter()
            .map(|lock| inheritable(*lock))
            .collect::<io::Result<Vec<_>>>()?;
        let values = locks
            .iter()
            .map(|lock| (lock.as_raw_handle() as usize).to_string())
            .collect::<Vec<_>>()
            .join(",");
        let mut env = env.to_vec();
        if !locks.is_empty() {
            env.push((locks_variable, values.as_str()));
        }
        start(program, args, &env, &standard, &locks)?
        // The duplicates close here: only the child has them now.
    };
    // Its ends of the pipes too, or the reads below would never see the end.
    drop((stdin, stdout, stderr));

    let input = input.map(<[u8]>::to_vec);
    // A child that never reads must not keep nüün waiting: its end breaks this write.
    std::thread::spawn(move || {
        let mut to_child = to_child;
        if let Some(input) = input {
            let _ = to_child.write_all(&input);
        }
    });
    let stdout = Reading::start(from_child, MAX_OUTPUT);
    let stderr = Reading::start(errors, MAX_ERRORS);

    let ended = child.wait(deadline.saturating_duration_since(Instant::now()))?;
    let Some(success) = ended else {
        return Err(Failure::TimedOut); // `child` ends its tree when it is dropped.
    };
    drop(child);
    Ok(Ended {
        success,
        stdout: stdout.finish(),
        stderr: stderr.finish(),
    })
}

/// A duplicate of `handle` that a child can inherit. The original stays as it was.
fn inheritable(handle: BorrowedHandle<'_>) -> io::Result<OwnedHandle> {
    let mut copy: HANDLE = null_mut();
    // SAFETY: both processes are this one, `handle` is open while it is borrowed, and `copy` is ours to write.
    let done = unsafe {
        let me = GetCurrentProcess();
        DuplicateHandle(
            me,
            handle.as_raw_handle(),
            me,
            &mut copy,
            0,
            1,
            DUPLICATE_SAME_ACCESS,
        )
    };
    if done == 0 {
        return Err(io::Error::last_os_error());
    }
    // SAFETY: a new handle that nobody else owns.
    Ok(unsafe { OwnedHandle::from_raw_handle(copy) })
}

/// A running child and the job that holds its tree. Dropping it ends whatever is left of the tree.
struct Child {
    process: OwnedHandle,
    _job: OwnedHandle,
}

impl Child {
    /// Whether it ended well, or `None` when it did not end in `limit`.
    fn wait(&self, limit: Duration) -> io::Result<Option<bool>> {
        // `u32::MAX` would be to wait forever.
        let limit =
            u32::try_from(limit.as_millis()).map_or(u32::MAX - 1, |ms| ms.min(u32::MAX - 1));
        // SAFETY: `process` is an open process handle.
        if unsafe { WaitForSingleObject(self.process.as_raw_handle(), limit) } != WAIT_OBJECT_0 {
            return Ok(None);
        }
        let mut code = 1_u32;
        // SAFETY: as above, and `code` is ours to write.
        if unsafe { GetExitCodeProcess(self.process.as_raw_handle(), &mut code) } == 0 {
            return Err(io::Error::last_os_error());
        }
        Ok(Some(code == 0))
    }
}

/// A job whose processes end when its only handle closes, also if it closes because nüün died.
fn job() -> io::Result<OwnedHandle> {
    // SAFETY: no attributes (so the handle is not inheritable) and no name.
    let handle = unsafe { CreateJobObjectW(null(), null()) };
    if handle.is_null() {
        return Err(io::Error::last_os_error());
    }
    // SAFETY: a new handle that nobody else owns.
    let job = unsafe { OwnedHandle::from_raw_handle(handle) };
    let limits = JOBOBJECT_EXTENDED_LIMIT_INFORMATION {
        BasicLimitInformation: JOBOBJECT_BASIC_LIMIT_INFORMATION {
            LimitFlags: JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE,
            ..Default::default()
        },
        ..Default::default()
    };
    // SAFETY: `limits` is the structure of that class, with its size, and outlives the call.
    let done = unsafe {
        SetInformationJobObject(
            job.as_raw_handle(),
            JobObjectExtendedLimitInformation,
            (&raw const limits).cast(),
            size_of::<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>() as u32,
        )
    };
    if done == 0 {
        return Err(io::Error::last_os_error());
    }
    Ok(job)
}

/// Starts the child suspended, puts it in its job, and only then lets it run.
fn start(
    program: &Path,
    args: &[&str],
    env: &[(&str, &str)],
    standard: &[OwnedHandle; 3],
    locks: &[OwnedHandle],
) -> io::Result<Child> {
    let (application, line) = command_line(program, args)?;
    let application = wide(application.as_os_str())?;
    // The system may write in it.
    let mut line = wide(&line)?;
    let environment = environment(env)?;
    let job = job()?;
    let handles: Vec<HANDLE> = standard
        .iter()
        .chain(locks)
        .map(AsRawHandle::as_raw_handle)
        .collect();
    let mut attributes = Attributes::inheriting(&handles)?;
    let startup = STARTUPINFOEXW {
        StartupInfo: STARTUPINFOW {
            cb: size_of::<STARTUPINFOEXW>() as u32,
            dwFlags: STARTF_USESTDHANDLES,
            hStdInput: handles[0],
            hStdOutput: handles[1],
            hStdError: handles[2],
            ..Default::default()
        },
        lpAttributeList: attributes.list(),
    };
    let mut started = PROCESS_INFORMATION::default();
    // SAFETY: the three texts end in NUL, `line` is writable, the environment ends in two NULs, and the attribute list,
    // the handles it names and `startup` (with its real size) outlive the call.
    let done = unsafe {
        CreateProcessW(
            application.as_ptr(),
            line.as_mut_ptr(),
            null(),
            null(),
            1,
            CREATE_SUSPENDED
                | CREATE_NO_WINDOW
                | CREATE_UNICODE_ENVIRONMENT
                | EXTENDED_STARTUPINFO_PRESENT,
            environment.as_ptr().cast(),
            null(),
            (&raw const startup).cast(),
            &mut started,
        )
    };
    if done == 0 {
        return Err(io::Error::last_os_error());
    }
    // SAFETY: two new handles that nobody else owns.
    let (process, thread) = unsafe {
        (
            OwnedHandle::from_raw_handle(started.hProcess),
            OwnedHandle::from_raw_handle(started.hThread),
        )
    };
    // SAFETY: the job, the process and its first thread are open. Without its job it never runs.
    let running = unsafe {
        AssignProcessToJobObject(job.as_raw_handle(), process.as_raw_handle()) != 0
            && ResumeThread(thread.as_raw_handle()) != u32::MAX
    };
    if !running {
        let error = io::Error::last_os_error();
        // SAFETY: as above; it is still suspended.
        unsafe { TerminateProcess(process.as_raw_handle(), 1) };
        return Err(error);
    }
    Ok(Child { process, _job: job })
}

/// The attribute list of one `CreateProcessW`, with the handles that the child inherits.
struct Attributes<'a> {
    // `usize` for its alignment.
    buffer: Vec<usize>,
    _handles: &'a [HANDLE],
}

impl<'a> Attributes<'a> {
    fn inheriting(handles: &'a [HANDLE]) -> io::Result<Self> {
        let mut size = 0_usize;
        // SAFETY: without a list it only says the size of one.
        unsafe { InitializeProcThreadAttributeList(null_mut(), 1, 0, &mut size) };
        let mut buffer = vec![0_usize; size.div_ceil(size_of::<usize>())];
        // SAFETY: the buffer has the size that the call asked for.
        if unsafe { InitializeProcThreadAttributeList(buffer.as_mut_ptr().cast(), 1, 0, &mut size) }
            == 0
        {
            return Err(io::Error::last_os_error());
        }
        let mut attributes = Self {
            buffer,
            _handles: handles,
        };
        // SAFETY: the list has room for one attribute, and `handles` lives as long as the list, which keeps the pointer.
        let done = unsafe {
            UpdateProcThreadAttribute(
                attributes.list(),
                0,
                PROC_THREAD_ATTRIBUTE_HANDLE_LIST as usize,
                handles.as_ptr().cast(),
                size_of_val(handles),
                null_mut(),
                null(),
            )
        };
        if done == 0 {
            return Err(io::Error::last_os_error());
        }
        Ok(attributes)
    }

    fn list(&mut self) -> LPPROC_THREAD_ATTRIBUTE_LIST {
        self.buffer.as_mut_ptr().cast()
    }
}

impl Drop for Attributes<'_> {
    fn drop(&mut self) {
        // SAFETY: the list was initialized and is deleted once.
        unsafe { DeleteProcThreadAttributeList(self.list()) };
    }
}

/// One output read to its end by its own thread, up to a limit.
struct Reading {
    kept: Arc<Mutex<Vec<u8>>>,
    done: Receiver<()>,
}

impl Reading {
    fn start(mut pipe: impl Read + Send + 'static, limit: usize) -> Self {
        let kept = Arc::new(Mutex::new(Vec::new()));
        let (told, done) = channel();
        let shared = Arc::clone(&kept);
        std::thread::spawn(move || {
            let mut block = vec![0_u8; 64 * 1024];
            loop {
                match pipe.read(&mut block) {
                    Ok(0) => break,
                    Ok(read) => {
                        let mut kept = shared.lock().unwrap_or_else(PoisonError::into_inner);
                        let room = limit.saturating_sub(kept.len()).min(read);
                        kept.extend_from_slice(&block[..room]);
                    }
                    Err(error) if error.kind() == io::ErrorKind::Interrupted => {}
                    Err(_) => break,
                }
            }
            let _ = told.send(());
        });
        Self { kept, done }
    }

    /// What was read once the child is gone. If something else holds the pipe open, what there is by then.
    fn finish(self) -> Vec<u8> {
        let _ = self.done.recv_timeout(DRAIN);
        std::mem::take(&mut *self.kept.lock().unwrap_or_else(PoisonError::into_inner))
    }
}

fn unusable(message: &str) -> io::Error {
    io::Error::new(io::ErrorKind::InvalidInput, message)
}

/// UTF-16 with its final NUL.
fn wide(text: &OsStr) -> io::Result<Vec<u16>> {
    let mut units: Vec<u16> = text.encode_wide().collect();
    if units.contains(&0) {
        return Err(unusable("a NUL inside a text for the child"));
    }
    units.push(0);
    Ok(units)
}

/// This process's environment with `changes`, as `CreateProcessW` wants it: sorted by name without case, each entry
/// with its NUL, and one more at the end.
fn environment(changes: &[(&str, &str)]) -> io::Result<Vec<u16>> {
    let folded = |name: &OsStr| name.to_string_lossy().to_uppercase();
    let mut all: BTreeMap<String, (OsString, OsString)> = std::env::vars_os()
        .map(|(name, value)| (folded(&name), (name, value)))
        .collect();
    for (name, value) in changes {
        all.insert(folded(OsStr::new(name)), (name.into(), value.into()));
    }
    let mut block = Vec::new();
    for (name, value) in all.values() {
        let mut entry = name.clone();
        entry.push("=");
        entry.push(value);
        block.extend(wide(&entry)?);
    }
    block.push(0);
    Ok(block)
}

/// The program to start and its command line. A `.cmd` or a `.bat` is run by the command interpreter, which reads the
/// line with rules of its own: there only texts with nothing special for it are accepted.
fn command_line(program: &Path, args: &[&str]) -> io::Result<(PathBuf, OsString)> {
    let text = program
        .to_str()
        .ok_or_else(|| unusable("the program's path is not Unicode"))?;
    let is_script = program
        .extension()
        .is_some_and(|e| e.eq_ignore_ascii_case("cmd") || e.eq_ignore_ascii_case("bat"));
    if !is_script {
        let mut line = String::new();
        for word in std::iter::once(&text).chain(args) {
            if !line.is_empty() {
                line.push(' ');
            }
            quote(word, &mut line);
        }
        return Ok((program.to_path_buf(), line.into()));
    }
    let plain = |arg: &&str| {
        !arg.is_empty()
            && arg
                .chars()
                .all(|c| c.is_ascii_alphanumeric() || "-_.:/\\".contains(c))
    };
    if text.contains(['"', '%', '\r', '\n']) || !args.iter().all(plain) {
        return Err(unusable(
            "the command interpreter would read that line another way",
        ));
    }
    let interpreter = std::env::var_os("SystemRoot")
        .map(PathBuf::from)
        .filter(|root| root.is_absolute())
        .unwrap_or_else(|| r"C:\Windows".into())
        .join("System32")
        .join("cmd.exe");
    let words = std::iter::once(format!("\"{text}\""))
        .chain(args.iter().map(|arg| (*arg).to_owned()))
        .collect::<Vec<_>>()
        .join(" ");
    // `/s` takes off the outer quotes only; `/d` skips the person's AutoRun.
    let line = format!("cmd.exe /d /e:on /v:off /s /c \"{words}\"");
    Ok((interpreter, line.into()))
}

/// Adds `word` so that the child's C runtime reads it back whole: backslashes only count before a quote.
fn quote(word: &str, line: &mut String) {
    if !word.is_empty() && !word.contains([' ', '\t', '"']) {
        line.push_str(word);
        return;
    }
    line.push('"');
    let mut backslashes = 0;
    for c in word.chars() {
        if c == '\\' {
            backslashes += 1;
        } else {
            if c == '"' {
                line.extend(std::iter::repeat_n('\\', backslashes + 1));
            }
            backslashes = 0;
        }
        line.push(c);
    }
    line.extend(std::iter::repeat_n('\\', backslashes));
    line.push('"');
}

#[cfg(test)]
mod tests {
    use super::*;

    /// A `.cmd` that hands its second word to a PowerShell script beside it, which every Windows has.
    fn script(dir: &Path, name: &str, body: &str) -> PathBuf {
        std::fs::write(dir.join(format!("{name}.ps1")), body).unwrap();
        let program = dir.join(format!("{name}.cmd"));
        std::fs::write(
            &program,
            "@powershell.exe -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"%~dpn0.ps1\" %2\r\n",
        )
        .unwrap();
        program
    }

    fn ask(program: &Path, input: &[u8], timeout: Duration) -> Result<Ended, Failure> {
        run(
            program,
            &["one", "two"],
            Some(input),
            &[("NUUN_TEST_VALUE", "a value")],
            timeout,
            "NUUN_TEST_LOCKS",
            &[],
        )
    }

    #[test]
    fn a_child_gets_its_input_its_words_and_its_environment() {
        let dir = tempfile::tempdir().unwrap();
        let program = script(
            dir.path(),
            "echo",
            "$text = [Console]::In.ReadToEnd()\n\
             [Console]::Out.Write(\"$text|$($args[0])|$env:NUUN_TEST_VALUE|$env:NUUN_TEST_LOCKS\")\n\
             [Console]::Error.Write('aside')\nexit 0",
        );
        let Ok(ended) = ask(&program, b"hello", Duration::from_secs(60)) else {
            panic!("it did not run");
        };
        assert!(ended.success);
        assert_eq!(String::from_utf8_lossy(&ended.stdout), "hello|two|a value|");
        assert_eq!(String::from_utf8_lossy(&ended.stderr), "aside");
    }

    #[test]
    fn a_failure_is_said_and_a_missing_program_too() {
        let dir = tempfile::tempdir().unwrap();
        let program = script(dir.path(), "fails", "exit 3");
        assert!(ask(&program, b"", Duration::from_secs(60)).is_ok_and(|ended| !ended.success));
        let missing = dir.path().join("none.exe");
        assert!(matches!(
            ask(&missing, b"", Duration::from_secs(60)),
            Err(Failure::Io(error)) if error.kind() == io::ErrorKind::NotFound
        ));
    }

    /// The interpreter waits for a grandchild that never ends: both have to go, and soon.
    #[test]
    fn a_child_out_of_time_ends_with_its_whole_tree() {
        let dir = tempfile::tempdir().unwrap();
        let program = script(
            dir.path(),
            "slow",
            "[IO.File]::WriteAllText(\"$PSScriptRoot\\pid.part\", \"$PID\")\n\
             [IO.File]::Move(\"$PSScriptRoot\\pid.part\", \"$PSScriptRoot\\pid\")\n\
             Start-Sleep -Seconds 120",
        );
        let started = Instant::now();
        assert!(matches!(
            ask(&program, b"", Duration::from_secs(10)),
            Err(Failure::TimedOut)
        ));
        assert!(started.elapsed() < Duration::from_secs(40));
        let pid: u32 = std::fs::read_to_string(dir.path().join("pid"))
            .expect("the grandchild started")
            .parse()
            .unwrap();
        while nu9ve_ipc::process(pid).is_some() {
            assert!(started.elapsed() < Duration::from_secs(60));
            std::thread::sleep(Duration::from_millis(20));
        }
    }

    /// The child sees the locks it is given, by the value it is told, and no other inheritable handle of this process.
    #[test]
    fn a_child_inherits_the_handles_of_its_list_and_no_other() {
        let dir = tempfile::tempdir().unwrap();
        let [given, unlisted] = ["given", "unlisted"].map(|name| {
            let path = dir.path().join(name);
            std::fs::write(&path, name).unwrap();
            std::fs::File::open(path).unwrap()
        });
        let unlisted = inheritable(unlisted.as_handle()).unwrap();
        let program = script(
            dir.path(),
            "handles",
            "function Name($value) {\n\
               try {\n\
                 $handle = New-Object Microsoft.Win32.SafeHandles.SafeFileHandle ([IntPtr][long]$value), $false\n\
                 $stream = New-Object IO.FileStream $handle, ([IO.FileAccess]::Read)\n\
                 if (-not $stream.CanSeek) { return 'none' }\n\
                 return (New-Object IO.StreamReader $stream).ReadToEnd()\n\
               } catch { return 'none' }\n\
             }\n\
             [Console]::Out.Write(\"$(Name $env:NUUN_TEST_LOCKS)|$(Name $env:NUUN_TEST_OTHER)\")",
        );
        let value = (unlisted.as_raw_handle() as usize).to_string();
        let ended = run(
            &program,
            &["one", "two"],
            None,
            &[("NUUN_TEST_OTHER", value.as_str())],
            Duration::from_secs(60),
            "NUUN_TEST_LOCKS",
            &[given.as_handle()],
        );
        let Ok(ended) = ended else {
            panic!("it did not run");
        };
        let said = String::from_utf8_lossy(&ended.stdout);
        let (mine, theirs) = said.split_once('|').unwrap();
        assert_eq!(mine, "given");
        assert_ne!(theirs, "unlisted");
    }

    #[test]
    fn a_line_is_read_back_as_it_was_written() {
        let line = |program: &str, args: &[&str]| {
            command_line(Path::new(program), args).map(|(_, line)| line.into_string().unwrap())
        };
        assert_eq!(
            line(
                r"C:\A b\x.exe",
                &["plain", "", r#"say "hi""#, r"C:\end here\"]
            )
            .unwrap(),
            r#""C:\A b\x.exe" plain "" "say \"hi\"" "C:\end here\\""#
        );
        assert!(
            line(r"C:\A b\x.cmd", &["nuun-retitle", "--json"])
                .unwrap()
                .ends_with(r#" /c ""C:\A b\x.cmd" nuun-retitle --json""#)
        );
        for arg in ["a&b", "%PATH%", "a b", ""] {
            assert!(line(r"C:\x.cmd", &[arg]).is_err(), "{arg}");
        }
    }

    #[test]
    fn a_change_replaces_the_variable_whatever_its_case() {
        let block = environment(&[("systemROOT", "changed")]).unwrap();
        let text = String::from_utf16_lossy(&block);
        assert!(text.ends_with("\0\0"));
        let entries: Vec<_> = text
            .split('\0')
            .filter(|entry| entry.to_uppercase().starts_with("SYSTEMROOT="))
            .collect();
        assert_eq!(entries, ["systemROOT=changed"]);
        assert!(environment(&[("A", "b\0c")]).is_err());
    }
}
