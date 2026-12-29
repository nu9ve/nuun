//! Backing up what Clipper transcribed and only keeps in its cache (docs/features/day-and-search.md, B2).
//!
//! `speech_backup_plan` says what is only on this machine, with something said, and writes nothing. `speech_backup`
//! copies to MEDIA the versions the person left chosen, exactly as they were reviewed: each with its whole folder,
//! verified, with the receipt of every other transcript (transcripts.rs). Nothing is ever deleted here, and Clipper's
//! cache is only read. A version is what one engine heard in one video; a video may have several.

use crate::catalog::Catalog;
use crate::integrations::{Integrations, invoke_clipper};
use crate::speech::{self, Archive, CLIPPER_TIMEOUT, Key, text};
use crate::transcripts::{self, AREA};
use crate::volumes::{self, Backend};
use nu9ve_json::{Error, Result, digest, require, uid};
use serde_json::{Value, json};
use std::collections::{BTreeMap, BTreeSet, HashSet};
use std::path::{Component, Path, PathBuf};

/// The start of what was said, enough to recognize the video.
const EXCERPT: usize = 160;
const STAMP_KEYS: [&str; 5] = ["device", "inode", "size", "mtime_ns", "ctime_ns"];

/// What the receipts say is already in MEDIA.
struct Saved {
    /// By place in the cache and size of the transcript: enough to count without reading it.
    sizes: HashSet<(String, u64)>,
    /// By place in the cache and content.
    contents: HashSet<(String, String)>,
}

impl Saved {
    fn read(catalog: &Catalog) -> Result<Self> {
        let archives: BTreeSet<String> = catalog
            .volumes()?
            .iter()
            .filter(|v| v["role"] == "archive")
            .map(|v| text(v, "id").to_owned())
            .collect();
        let mut saved = Self {
            sizes: HashSet::new(),
            contents: HashSet::new(),
        };
        for receipt in speech::receipts(catalog)? {
            // A disk that is no longer a backup keeps nothing for us.
            if !archives.contains(text(&receipt, "volume_id")) {
                continue;
            }
            for file in receipt["files"].as_array().into_iter().flatten() {
                if let Some(place) = file["cache"]["place"].as_str() {
                    saved
                        .sizes
                        .insert((place.to_owned(), file["bytes"].as_u64().unwrap_or_default()));
                    saved
                        .contents
                        .insert((place.to_owned(), text(file, "sha256").to_owned()));
                }
            }
        }
        Ok(saved)
    }
}

/// How many videos have something said that is only in the cache, for the notice. Null with a Clipper that does not
/// count words yet.
pub(crate) fn unsaved(catalog: &Catalog, root: &Path, entries: &[Value]) -> Result<Value> {
    let saved = Saved::read(catalog)?;
    let mut videos = BTreeSet::new();
    for entry in entries {
        let Some(words) = entry["words"].as_u64() else {
            return Ok(Value::Null);
        };
        let place = speech::cache_place(root, entry);
        let bytes = entry["bytes"].as_u64().unwrap_or_default();
        if words > 0 && !saved.sizes.contains(&(place, bytes)) {
            videos.insert((text(entry, "source_name"), entry["source_bytes"].as_u64()));
        }
    }
    Ok(json!(videos.len()))
}

struct Version {
    /// Its transcript's place in the cache.
    place: String,
    /// Of everything in its folder: what was reviewed is what is copied.
    digest: String,
    entry: Value,
}

impl Version {
    fn transcript(&self) -> &Path {
        Path::new(text(&self.entry, "path"))
    }

    fn files(&self) -> impl Iterator<Item = &Value> {
        self.entry["files"].as_array().into_iter().flatten()
    }

    fn sha(&self) -> &str {
        self.files()
            .find(|f| f["path"] == self.entry["path"])
            .map_or("", |f| text(f, "sha256"))
    }

    /// Its folder in MEDIA: the same for the same content, so copying it again finds it there.
    fn folder(&self) -> String {
        let engine: String = text(&self.entry, "model")
            .split(':')
            .next()
            .unwrap_or_default()
            .chars()
            .filter(|c| c.is_ascii_alphanumeric() || "-_.".contains(*c))
            .take(40)
            .collect();
        let engine = engine.trim_matches('.');
        let engine = if engine.is_empty() { "motor" } else { engine };
        format!("{engine}-{}", &self.digest[..12])
    }
}

fn file_name(path: &str) -> &str {
    Path::new(path)
        .file_name()
        .and_then(|name| name.to_str())
        .unwrap_or_default()
}

/// Clipper's list with the files of each version, checked before anything of it is opened. `Err` when it is too old
/// to give it.
fn versions(report: Value) -> Result<(Vec<Version>, u64)> {
    let invalid = || {
        Error::new(
            "clipper_invalid",
            "Lista de transcripciones de Clipper desconocida",
        )
    };
    let root = PathBuf::from(text(&report, "root"));
    let skipped = report["skipped"].as_u64().unwrap_or_default();
    let mut found = Vec::new();
    for entry in speech::cached_entries(report)? {
        let folder = Path::new(text(&entry, "path"))
            .parent()
            .map(Path::to_path_buf);
        let files = entry["files"].as_array().ok_or_else(outdated)?;
        require(
            entry["words"].is_u64() && entry["source_bytes"].is_u64(),
            "clipper_invalid",
            "Lista de transcripciones de Clipper desconocida",
        )?;
        let mut names = Vec::new();
        for file in files {
            let path = Path::new(text(file, "path"));
            let sha = text(file, "sha256");
            let plain = path
                .components()
                .all(|c| !matches!(c, Component::ParentDir | Component::CurDir));
            let right = plain
                && path.parent().map(Path::to_path_buf) == folder
                && !file_name(text(file, "path")).is_empty()
                && file["bytes"].is_u64()
                && file["bytes"] == file["stamp"]["size"]
                && sha.len() == 64
                && sha
                    .bytes()
                    .all(|c| c.is_ascii_digit() || (b'a'..=b'f').contains(&c))
                && STAMP_KEYS.iter().all(|key| file["stamp"][*key].is_number());
            if !right {
                return Err(invalid());
            }
            names.push(json!([file_name(text(file, "path")), sha]));
        }
        let version = Version {
            place: speech::cache_place(&root, &entry),
            digest: digest(&json!(names)),
            entry,
        };
        if version.sha().is_empty() {
            return Err(invalid());
        }
        found.push(version);
    }
    Ok((found, skipped))
}

fn outdated() -> Error {
    Error::new(
        "clipper_outdated",
        "Este Clipper todavía no puede dar sus transcripciones para respaldarlas; actualízalo",
    )
}

fn ask(catalog: &Catalog) -> Result<Value> {
    let command = Integrations::read(catalog)?.clipper_executable()?;
    invoke_clipper(
        &command,
        &["transcripts-cached", "--files"],
        CLIPPER_TIMEOUT,
        None,
    )
    // One without `--files` refuses the order itself.
    .map_err(|error| {
        if error.code == "clipper_failed" {
            outdated()
        } else {
            error
        }
    })
}

/// The video a version belongs to: a backed-up file, or only its name and size.
fn linked<'a>(archive: &'a Archive, version: &Version) -> Option<&'a Key> {
    archive.only(
        text(&version.entry, "source_name"),
        version.entry["source_bytes"].as_u64()?,
    )
}

/// Where a version goes inside MEDIA. Next to what a project's closeout keeps of the same clip when its video is in
/// the catalog; apart, by name and size, when it is not.
fn target(archive: &Archive, version: &Version) -> Result<String> {
    if let Some(key) = linked(archive, version) {
        let clip = transcripts::target_folder(&archive.place[key])?;
        return Ok(format!("{AREA}/{clip}/versiones/{}", version.folder()));
    }
    let name = text(&version.entry, "source_name");
    let stem: String = crate::rules::portable(name)
        .replace('/', "_")
        .rsplit_once('.')
        .map_or_else(
            || crate::rules::portable(name).replace('/', "_"),
            |(stem, _)| stem.to_owned(),
        )
        .trim_start_matches('.')
        .chars()
        .take(80)
        .collect();
    let which = digest(&json!([name, version.entry["source_bytes"]]));
    Ok(format!(
        "{AREA}/sin-ficha/{}-{}/{}",
        stem.trim(),
        &which[..8],
        version.folder()
    ))
}

/// The backup disk: the one named, or the only one there is.
fn archive_volume(catalog: &Catalog, wanted: &str) -> Result<Value> {
    if !wanted.is_empty() {
        let volume = catalog.volume(wanted)?;
        require(
            volume["role"] == "archive",
            "invalid_role",
            "Elige un volumen de respaldo",
        )?;
        return Ok(volume);
    }
    let mut archives = catalog
        .volumes()?
        .into_iter()
        .filter(|v| v["role"] == "archive");
    match (archives.next(), archives.next()) {
        (Some(only), None) => Ok(only),
        _ => Err(Error::new("invalid_role", "Elige un volumen de respaldo")),
    }
}

/// The `speech_backup_plan` method: `archive` (optional when there is only one). What is only in Clipper's cache with
/// something said, by video. It writes nothing.
pub fn plan(home: &Path, backend: &dyn Backend, params: &Value) -> Result<Value> {
    let catalog = Catalog::open(home)?;
    let report = ask(&catalog)?;
    plan_with(&catalog, backend, params, report)
}

fn plan_with(
    catalog: &Catalog,
    backend: &dyn Backend,
    params: &Value,
    report: Value,
) -> Result<Value> {
    let volume = archive_volume(catalog, text(params, "archive"))?;
    let here = volumes::online(backend, &volume);
    let archive = speech::archive(catalog)?;
    let saved = Saved::read(catalog)?;
    let (versions, skipped) = versions(report)?;
    let (mut silent, mut kept) = (0, 0);
    let mut videos: BTreeMap<(bool, String), Vec<&Version>> = BTreeMap::new();
    for version in &versions {
        if version.entry["words"] == 0 {
            silent += 1;
        } else if saved
            .contents
            .contains(&(version.place.clone(), version.sha().to_owned()))
        {
            kept += 1;
        } else {
            let video = match linked(&archive, version) {
                Some(key) => (true, json!(key).to_string()),
                None => (
                    false,
                    json!([version.entry["source_name"], version.entry["source_bytes"]])
                        .to_string(),
                ),
            };
            videos.entry(video).or_default().push(version);
        }
    }
    let mut rows = Vec::new();
    for ((has_record, id), versions) in videos {
        let first = &versions[0].entry;
        let mut row = json!({"id": id, "linked": has_record, "name": first["source_name"],
            "duration": versions.iter().filter_map(|v| v.entry["duration"].as_f64()).fold(0.0, f64::max),
            "month": null, "project": "", "at": null});
        if let Some(key) = linked(&archive, versions[0]) {
            row["name"] = json!(archive.name[key]);
            let folder = transcripts::target_folder(&archive.place[key])?;
            if !folder.starts_with("sin-fecha/") {
                row["month"] = json!(folder[..7]);
            }
            if let Some(asset) = speech::asset_of(catalog, key)?
                && let Some(asset) = catalog
                    .json_rows("SELECT payload FROM assets WHERE id=?", [asset])?
                    .into_iter()
                    .next()
            {
                row["project"] = json!(text(&asset, "project"));
                row["at"] = json!(crate::days::recorded_at(&asset));
            }
        }
        row["versions"] = versions
            .iter()
            .map(|version| {
                json!({"id": version.place, "digest": version.digest, "words": version.entry["words"],
                    "model": version.entry["model"], "stored_ms": version.entry["stored_ms"],
                    "files": version.files().count(),
                    "bytes": version.files().filter_map(|f| f["bytes"].as_u64()).sum::<u64>(),
                    "excerpt": excerpt(version.transcript())})
            })
            .collect();
        rows.push(row);
    }
    // The latest first; the ones without a date, by name.
    rows.sort_by(|a, b| {
        (b["month"].as_str(), b["at"].as_i64())
            .cmp(&(a["month"].as_str(), a["at"].as_i64()))
            .then_with(|| text(a, "name").cmp(text(b, "name")))
    });
    Ok(
        json!({"archive": {"id": volume["id"], "name": volume["name"], "online": here.is_some(),
            "free": here.map_or(Value::Null, |info| info["free"].clone())},
        "videos": rows, "silent": silent, "saved": kept, "skipped": skipped}),
    )
}

fn excerpt(path: &Path) -> String {
    let said = speech::transcript(path).map_or_else(Vec::new, |t| t.lines);
    let mut start = String::new();
    for line in said {
        if start.chars().count() >= EXCERPT {
            break;
        }
        if !start.is_empty() {
            start.push(' ');
        }
        start.push_str(&line.text);
    }
    if start.chars().count() > EXCERPT {
        start = start.chars().take(EXCERPT).collect::<String>();
        start.push('…');
    }
    start
}

/// The `speech_backup_text` method: everything one version says, to read it before choosing. `version` is its `id`
/// in the plan; no path is taken from outside.
pub fn read(home: &Path, params: &Value) -> Result<Value> {
    let catalog = Catalog::open(home)?;
    let command = Integrations::read(&catalog)?.clipper_executable()?;
    let report = invoke_clipper(&command, &["transcripts-cached"], CLIPPER_TIMEOUT, None)?;
    read_with(params, report)
}

fn read_with(params: &Value, report: Value) -> Result<Value> {
    let gone = || {
        Error::new(
            "unknown_transcript",
            "Esa transcripción ya no está en Clipper; revisa de nuevo",
        )
    };
    let root = PathBuf::from(text(&report, "root"));
    let wanted = text(params, "version");
    let entry = speech::cached_entries(report)?
        .into_iter()
        .find(|entry| speech::cache_place(&root, entry) == wanted)
        .ok_or_else(gone)?;
    let said = speech::transcript(Path::new(text(&entry, "path"))).ok_or_else(gone)?;
    Ok(
        json!({"version": wanted, "lines": said.lines.iter().enumerate()
        .map(|(n, line)| json!({"line": n, "start": line.from, "text": line.text})).collect::<Vec<_>>()}),
    )
}

/// The `speech_backup` method: `versions` (each `{id, digest}` as the plan gave it), `archive` and `progress_id`.
pub fn apply(home: &Path, backend: &dyn Backend, params: &Value) -> Result<Value> {
    let catalog = Catalog::open(home)?;
    let report = ask(&catalog)?;
    apply_with(home, backend, &catalog, params, report)
}

fn apply_with(
    home: &Path,
    backend: &dyn Backend,
    catalog: &Catalog,
    params: &Value,
    report: Value,
) -> Result<Value> {
    let volume = archive_volume(catalog, text(params, "archive"))?;
    let chosen = params["versions"]
        .as_array()
        .filter(|chosen| !chosen.is_empty())
        .ok_or_else(|| {
            Error::new(
                "invalid_params",
                "Elige al menos una transcripción para respaldar",
            )
        })?;
    let info = volumes::check(backend, &volume)?;
    let archive = speech::archive(catalog)?;
    let root = report["root"].clone();
    let (versions, _) = versions(report)?;
    let mut by_place: BTreeMap<&str, &Version> =
        versions.iter().map(|v| (v.place.as_str(), v)).collect();
    let mut entries = Vec::new();
    for wanted in chosen {
        // Each one once, and only as it was reviewed.
        let version = by_place
            .remove(text(wanted, "id"))
            .filter(|version| version.digest == text(wanted, "digest"))
            .ok_or_else(|| {
                Error::new(
                    "source_changed",
                    "Una transcripción cambió desde la revisión; revisa de nuevo",
                )
            })?;
        entries.extend(files(catalog, &archive, version)?);
    }
    let bytes: u64 = entries.iter().filter_map(|e| e["bytes"].as_u64()).sum();
    require(
        info["free"].as_u64().is_none_or(|free| bytes <= free),
        "insufficient_space",
        format!("No caben en {}", text(&volume, "name")),
    )?;
    let plan = json!({"schema": "nu9ve-transcripts-plan/1", "archive_id": volume["id"],
        "exports": [{"cache_root": root, "digest": digest(&json!(chosen))}], "notes": [],
        "files": entries.len(), "bytes": bytes, "entries": entries});
    let progress = params["progress_id"].as_str().filter(|id| !id.is_empty());
    let mut result = transcripts::copy_pausable(home, backend, &plan, &uid()?, progress)?;
    result["versions"] = json!(chosen.len());
    Ok(result)
}

/// The files of one version as the verified copy takes them, the transcript last: its receipt says that all of the
/// version is there.
fn files(catalog: &Catalog, archive: &Archive, version: &Version) -> Result<Vec<Value>> {
    let folder = target(archive, version)?;
    let key = linked(archive, version);
    let asset = match key {
        Some(key) => speech::asset_of(catalog, key)?,
        None => None,
    };
    let entry = &version.entry;
    let mut found: Vec<Value> = version
        .files()
        .map(|file| {
            let name = file_name(text(file, "path"));
            let format = if name == "metadata.json" {
                name
            } else {
                [
                    "transcript.json",
                    "provider-response.json",
                    "srt",
                    "vtt",
                    "ass",
                ]
                .into_iter()
                .find(|format| name.ends_with(&format!(".{format}")))
                .unwrap_or("other")
            };
            json!({"path": file["path"], "format": format, "bytes": file["bytes"], "sha256": file["sha256"],
                "stamp": file["stamp"], "asset_id": asset, "member": key.map(|k| &k.1),
                "member_destination": key.map(|k| &archive.place[k]), "action": "copy",
                "target": format!("{folder}/{}", crate::rules::portable(name))})
        })
        .collect();
    found.sort_by_key(|file| file["path"] == entry["path"]);
    if let Some(transcript) = found.last_mut() {
        transcript["format"] = json!("transcript.json");
        transcript["cache"] = json!({"place": version.place, "modified_ms": entry["modified_ms"],
            "stored_ms": entry["stored_ms"], "words": entry["words"], "model": entry["model"],
            "source_name": entry["source_name"], "source_bytes": entry["source_bytes"]});
    }
    Ok(found)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::speech::tests::{World, spoken};

    const SAID: [&str; 2] = ["hola a todos", "[música] empezamos"];

    /// A version in Clipper's cache, as `transcripts-cached --files` lists it.
    fn version(w: &World, place: &str, video: (&str, u64), stored: u64, said: &[&str]) -> Value {
        let folder = w.cache.join(place);
        std::fs::create_dir_all(&folder).unwrap();
        let transcript = folder.join("clip.transcript.json");
        std::fs::write(&transcript, spoken(said)).unwrap();
        std::fs::write(folder.join("clip.srt"), said.join("\n")).unwrap();
        std::fs::write(
            folder.join("metadata.json"),
            json!({"source_name": video.0, "place": place}).to_string(),
        )
        .unwrap();
        let tree = crate::tree::Root::open(&folder).unwrap();
        let files: Vec<Value> = ["clip.srt", "clip.transcript.json", "metadata.json"]
            .into_iter()
            .map(|name| {
                let (sha, mut stamp) = crate::release::checked_hash(&tree, name).unwrap().unwrap();
                stamp["device"] = json!(1);
                json!({"path": folder.join(name), "bytes": stamp["size"], "sha256": sha, "stamp": stamp})
            })
            .collect();
        let words = said
            .iter()
            .flat_map(|line| line.split_whitespace())
            .filter(|word| !word.starts_with('['))
            .count();
        json!({"path": transcript, "bytes": files[1]["bytes"], "modified_ms": stored, "stored_ms": stored,
            "source_name": video.0, "source_bytes": video.1, "duration": 10.0, "model": "mlx_whisper:org/modelo",
            "language": "es", "words": words, "files": files})
    }

    fn review(w: &World, list: &[Value]) -> Value {
        let catalog = Catalog::open(&w.s.home).unwrap();
        plan_with(&catalog, &w.s.backend, &json!({}), w.list(list)).unwrap()
    }

    fn chosen(plan: &Value) -> Vec<Value> {
        plan["videos"]
            .as_array()
            .unwrap()
            .iter()
            .flat_map(|video| video["versions"].as_array().unwrap().clone())
            .collect()
    }

    fn back_up(w: &World, list: &[Value], versions: &[Value]) -> Result<Value> {
        let catalog = Catalog::open(&w.s.home).unwrap();
        let params = json!({"archive": "MEDIA", "versions": versions});
        crate::action::within(|| {
            apply_with(&w.s.home, &w.s.backend, &catalog, &params, w.list(list))
        })
    }

    fn kept_files(w: &World) -> Vec<String> {
        fn walk(at: &Path, root: &Path, found: &mut Vec<String>) {
            for entry in std::fs::read_dir(at).into_iter().flatten().flatten() {
                let path = entry.path();
                if path.is_dir() {
                    walk(&path, root, found);
                } else {
                    let rest = path.strip_prefix(root).unwrap();
                    found.push(rest.to_string_lossy().replace('\\', "/"));
                }
            }
        }
        let mut found = Vec::new();
        let area = w.s.archive.join(AREA);
        walk(&area, &area, &mut found);
        found.sort();
        found
    }

    #[test]
    fn what_was_reviewed_is_copied_whole_and_is_not_offered_again() {
        let w = World::new();
        w.video("a", "uno.mp4", 10, "cine", 0);
        w.sql(
            "UPDATE copies SET payload=json_set(payload,'$.destination','001_raw/video/2026/10/_uno.mp4')",
            [],
        );
        let list = [
            version(&w, "f1/v1", ("uno.mp4", 10), 1000, &SAID),
            version(&w, "f1/v2", ("uno.mp4", 10), 500, &["hola"]),
            version(&w, "f2/v1", ("perdido.mov", 99), 3000, &["qué tal"]),
            version(&w, "f3/v1", ("viento.mov", 5), 3000, &["[viento]"]),
        ];
        let plan = review(&w, &list);
        assert_eq!((&plan["silent"], &plan["saved"]), (&json!(1), &json!(0)));
        assert_eq!(plan["archive"]["online"], true);
        let videos = plan["videos"].as_array().unwrap();
        assert_eq!(videos.len(), 2);
        let (first, loose) = (&videos[0], &videos[1]);
        assert_eq!(
            (
                &first["name"],
                &first["linked"],
                &first["month"],
                &first["project"]
            ),
            (
                &json!("_uno.mp4"),
                &json!(true),
                &json!("2026/10"),
                &json!("cine")
            )
        );
        assert_eq!(first["versions"].as_array().unwrap().len(), 2);
        assert_eq!(first["versions"][0]["files"], 3);
        assert_eq!(
            first["versions"][0]["excerpt"],
            "hola a todos [música] empezamos"
        );
        assert_eq!(
            (&loose["name"], &loose["linked"], &loose["month"]),
            (&json!("perdido.mov"), &json!(false), &Value::Null)
        );
        // Counted the same without the files, for the notice.
        assert_eq!(w.refresh(Ok(w.list(&list)))["unsaved"], 2);
        assert_eq!(w.ask(json!({"q": ""}))["unsaved"], 2);

        let before: Vec<_> = list
            .iter()
            .map(|v| std::fs::read(text(v, "path")).unwrap())
            .collect();
        let done = back_up(&w, &list, &chosen(&plan)).unwrap();
        assert_eq!(
            (&done["copied"], &done["adopted"], &done["versions"]),
            (&json!(9), &json!(0), &json!(3))
        );
        let kept = kept_files(&w);
        assert_eq!(kept.len(), 9);
        assert_eq!(
            kept.iter()
                .filter(|f| f.starts_with("2026/10/_uno/versiones/mlx_whisper-"))
                .count(),
            6,
            "{kept:?}"
        );
        assert_eq!(
            kept.iter()
                .filter(|f| f.starts_with("sin-ficha/perdido-"))
                .count(),
            3
        );
        // The cache is as it was.
        let after: Vec<_> = list
            .iter()
            .map(|v| std::fs::read(text(v, "path")).unwrap())
            .collect();
        assert_eq!(before, after);

        let again = review(&w, &list);
        assert_eq!((&again["videos"], &again["saved"]), (&json!([]), &json!(3)));
        // Nothing is read again: it is the same transcript, now also in MEDIA.
        let refreshed = w.refresh(Ok(w.list(&list)));
        assert_eq!(
            (&refreshed["unsaved"], &refreshed["read"]),
            (&json!(0), &json!(0))
        );
        // Cleared from Clipper, it is still found, read from MEDIA.
        assert_eq!(w.refresh(Ok(w.list(&[])))["read"], 0);
        assert_eq!(w.names("empezamos"), ["_uno.mp4"]);
        std::fs::remove_file(w.s.home.join("speech-index.sqlite3")).unwrap();
        assert_eq!(w.refresh(Ok(w.list(&[])))["read"], 1);
        assert_eq!(w.names("empezamos"), ["_uno.mp4"]);
        // The one without a record joins when its video is backed up.
        w.video("b", "perdido.mov", 99, "viaje", 1);
        w.refresh(Ok(w.list(&[])));
        assert_eq!(w.names("tal"), ["_perdido.mov"]);
    }

    #[test]
    fn only_what_was_reviewed_and_a_new_version_is_added_beside() {
        let w = World::new();
        w.video("a", "uno.mp4", 10, "cine", 0);
        let first = version(&w, "f1/v1", ("uno.mp4", 10), 1000, &SAID);
        let other = version(&w, "f2/v1", ("dos.mp4", 20), 1000, &["adiós"]);
        let reviewed = chosen(&review(&w, &[first.clone(), other.clone()]));
        // Transcribed again in the same place since.
        let changed = version(&w, "f1/v1", ("uno.mp4", 10), 2000, &["otra cosa"]);
        let now = [changed, other];
        assert_eq!(
            back_up(&w, &now, &reviewed).unwrap_err().code,
            "source_changed"
        );
        assert_eq!(
            back_up(&w, &now[..1], &reviewed[1..]).unwrap_err().code,
            "source_changed"
        );
        assert_eq!(back_up(&w, &now, &[]).unwrap_err().code, "invalid_params");
        assert!(kept_files(&w).is_empty());
        // Only the chosen one.
        let reviewed = chosen(&review(&w, &now));
        let one = reviewed
            .iter()
            .find(|v| v["id"].as_str().unwrap().starts_with("f1"))
            .unwrap();
        assert_eq!(
            back_up(&w, &now, std::slice::from_ref(one)).unwrap()["copied"],
            3
        );
        assert_eq!(kept_files(&w).len(), 3);
        let left = review(&w, &now);
        assert_eq!(left["videos"].as_array().unwrap().len(), 1);
        assert_eq!(left["videos"][0]["name"], "dos.mp4");
        // Once more in the same place: beside the first, which stays.
        let newer = [version(&w, "f1/v1", ("uno.mp4", 10), 3000, &["la tercera"])];
        back_up(&w, &newer, &chosen(&review(&w, &newer))).unwrap();
        assert_eq!(kept_files(&w).len(), 6);
    }

    #[test]
    fn one_that_stops_keeps_what_was_verified_and_goes_on() {
        let w = World::new();
        w.video("a", "uno.mp4", 10, "cine", 0);
        let list = [
            version(&w, "f1/v1", ("uno.mp4", 10), 1000, &SAID),
            version(&w, "f2/v1", ("dos.mp4", 20), 1000, &["adiós"]),
        ];
        let reviewed = chosen(&review(&w, &list));
        // The second version's transcript changes under the copy.
        let path = w.cache.join("f2/v1/clip.transcript.json");
        let good = std::fs::read(&path).unwrap();
        std::fs::write(&path, "{}").unwrap();
        assert_eq!(
            back_up(&w, &list, &reviewed).unwrap_err().code,
            "source_changed"
        );
        std::fs::write(&path, good).unwrap();
        let list = [
            list[0].clone(),
            version(&w, "f2/v1", ("dos.mp4", 20), 1000, &["adiós"]),
        ];
        let left = review(&w, &list);
        assert_eq!(
            (&left["saved"], left["videos"].as_array().unwrap().len()),
            (&json!(1), 1)
        );
        // Its two files that were already there are adopted.
        let done = back_up(&w, &list, &chosen(&left)).unwrap();
        assert_eq!((&done["copied"], &done["adopted"]), (&json!(1), &json!(2)));
    }

    #[test]
    fn lists_that_cannot_be_trusted_or_come_short_are_refused() {
        let mut w = World::new();
        w.video("a", "uno.mp4", 10, "cine", 0);
        let good = version(&w, "f1/v1", ("uno.mp4", 10), 1000, &SAID);
        let catalog = Catalog::open(&w.s.home).unwrap();
        let code = |entry: &Value| {
            plan_with(
                &catalog,
                &w.s.backend,
                &json!({}),
                w.list(std::slice::from_ref(entry)),
            )
            .unwrap_err()
            .code
        };
        let mut old = good.clone();
        old.as_object_mut().unwrap().remove("files");
        assert_eq!(code(&old), "clipper_outdated");
        for (field, value) in [
            ("path", json!(w.cache.join("f1/otro/clip.srt"))),
            ("path", json!(w.cache.join("f1/v1/../v1/clip.srt"))),
            ("sha256", json!("no")),
            ("bytes", json!(1)),
        ] {
            let mut bad = good.clone();
            bad["files"][0][field] = value;
            assert_eq!(code(&bad), "clipper_invalid", "{field}");
        }
        // Without counts nothing is said of how many are missing.
        let mut without = good.clone();
        without.as_object_mut().unwrap().remove("words");
        assert_eq!(w.refresh(Ok(w.list(&[without])))["unsaved"], Value::Null);
        // The text is read by its id, never by a path.
        let read =
            |id: &str| read_with(&json!({"version": id}), w.list(std::slice::from_ref(&good)));
        let said = read("f1/v1/clip.transcript.json").unwrap();
        assert_eq!(
            said["lines"][1],
            json!({"line": 1, "start": 5.0, "text": "[música] empezamos"})
        );
        assert_eq!(
            read(text(&good, "path")).unwrap_err().code,
            "unknown_transcript"
        );
        // With MEDIA away it can be reviewed, not copied.
        let away = crate::volumes::normalize(&w.s.archive);
        w.s.backend.offline.insert(away);
        let list = [good.clone()];
        let plan = review(&w, &list);
        assert_eq!(plan["archive"]["online"], false);
        assert!(back_up(&w, &list, &chosen(&plan)).is_err());
    }
}
