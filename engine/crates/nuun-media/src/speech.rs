//! Lo dicho: searching what was said in the backed-up videos, and in the notes (docs/features/day-and-search.md §2).
//!
//! The index (`speech-index.sqlite3`) is derived: the lines of the transcripts nüün keeps in MEDIA and of the ones in
//! Clipper's cache that belong to exactly one backed-up file. Deleting it loses nothing. `speech_refresh` is the only
//! one that writes here, and only there; it never touches a transcript, a disk or the catalog (backing the transcripts
//! up is speech_backup.rs). Notes are read when asked, so their text is not kept twice. The index never leaves this machine and no assistant reads it.

use crate::catalog::{Catalog, operation_lock};
use crate::integrations::{Integrations, invoke_clipper};
use crate::volumes::{self, Backend, Cached};
use nu9ve_json::{Error, Result, digest, require};
use rusqlite::{Connection, OpenFlags, OptionalExtension};
use serde_json::{Value, json};
use std::collections::{BTreeMap, BTreeSet, HashMap};
use std::path::{Path, PathBuf};
use std::time::Duration;

const FILE: &str = "speech-index.sqlite3";
const SCHEMA: i64 = 1;
/// Clipper only opens a small file for each transcript.
pub(crate) const CLIPPER_TIMEOUT: Duration = Duration::from_secs(120);
/// nu9ve-transcript-v1 §1.
const MAX_TRANSCRIPT: u64 = 64 * 1024 * 1024;
/// The row of a line is its clip's id times this, plus its place in the transcript.
const LINES: i64 = 100_000;
const MAX_QUERY: usize = 200;
const MAX_TERMS: usize = 12;
const MAX_GROUPS: usize = 200;
const MAX_HITS: usize = 30;
/// What `highlight` puts around a match; no line keeps a control character.
const OPEN: char = '\u{2}';
const CLOSE: char = '\u{3}';

pub(crate) fn text<'a>(value: &'a Value, key: &str) -> &'a str {
    value[key].as_str().unwrap_or_default()
}

fn index_error(error: rusqlite::Error) -> Error {
    Error::new(
        "speech_index_error",
        format!("No se pudo usar el índice de lo dicho: {error}"),
    )
}

// MARK: The index

/// Each line with the next one beside it (`pair`), so words said across two lines are found too.
const LINES_TABLE: &str = "CREATE VIRTUAL TABLE lines USING fts5(text, pair, from_s UNINDEXED, to_s UNINDEXED, \
     tokenize=\"unicode61 remove_diacritics 2\");";

fn create(db: &Connection) -> rusqlite::Result<()> {
    db.execute_batch(&format!(
        "CREATE TABLE clips(id INTEGER PRIMARY KEY, job_id TEXT NOT NULL, member TEXT NOT NULL, asset_id TEXT NOT NULL,
            name TEXT NOT NULL, duration REAL, origin TEXT NOT NULL, stamp TEXT NOT NULL, lines INTEGER NOT NULL,
            UNIQUE(job_id, member));
         CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);
         {LINES_TABLE}
         PRAGMA user_version={SCHEMA};"
    ))
}

fn index_path(home: &Path) -> Result<PathBuf> {
    let path = home.join(FILE);
    require(
        !path.is_symlink(),
        "unsafe_state",
        "Speech index must not be a symlink",
    )?;
    Ok(path)
}

/// The index to read; `None` while there is none, or it is from another version.
fn open(home: &Path) -> Result<Option<Connection>> {
    let path = index_path(home)?;
    if !path.exists() {
        return Ok(None);
    }
    let db = Connection::open_with_flags(
        &path,
        OpenFlags::SQLITE_OPEN_READ_ONLY | OpenFlags::SQLITE_OPEN_NO_MUTEX,
    )
    .map_err(index_error)?;
    db.busy_timeout(Duration::from_secs(5))
        .map_err(index_error)?;
    let version = db.query_row("PRAGMA user_version", [], |r| r.get::<_, i64>(0));
    Ok(version.is_ok_and(|v| v == SCHEMA).then_some(db))
}

/// The index to write. One from another version, or damaged, is made again: everything in it can be read again.
fn writable(home: &Path) -> Result<Connection> {
    let path = index_path(home)?;
    if open(home)?.is_none() && path.exists() {
        std::fs::remove_file(&path).map_err(|e| nu9ve_volumes::fs::io_error(e, &path))?;
    }
    let mut options = std::fs::OpenOptions::new();
    options.write(true).create(true).truncate(false);
    #[cfg(unix)]
    {
        use std::os::unix::fs::OpenOptionsExt;
        options.mode(0o600).custom_flags(libc::O_NOFOLLOW);
    }
    options
        .open(&path)
        .map_err(|e| nu9ve_volumes::fs::io_error(e, &path))?;
    let db = Connection::open_with_flags(
        &path,
        OpenFlags::SQLITE_OPEN_READ_WRITE | OpenFlags::SQLITE_OPEN_NO_MUTEX,
    )
    .map_err(index_error)?;
    db.busy_timeout(Duration::from_secs(5))
        .map_err(index_error)?;
    let version: i64 = db
        .query_row("PRAGMA user_version", [], |r| r.get(0))
        .map_err(index_error)?;
    if version != SCHEMA {
        create(&db).map_err(index_error)?;
    }
    Ok(db)
}

// MARK: What there is to index

/// A backed-up file: its job and its path there.
pub(crate) type Key = (String, String);

pub(crate) struct Archive {
    /// By name (as recorded and as filed) and size.
    by_name: HashMap<(String, u64), BTreeSet<Key>>,
    sha: HashMap<Key, String>,
    /// How it is called in the backup.
    pub(crate) name: HashMap<Key, String>,
    /// The last place it was filed at.
    pub(crate) place: HashMap<Key, String>,
    /// By disk and place there.
    by_place: HashMap<(String, String), Key>,
}

fn base_name(path: &str) -> &str {
    path.rsplit('/').next().unwrap_or_default()
}

pub(crate) fn archive(catalog: &Catalog) -> Result<Archive> {
    let mut found = Archive {
        by_name: HashMap::new(),
        sha: HashMap::new(),
        name: HashMap::new(),
        place: HashMap::new(),
        by_place: HashMap::new(),
    };
    for volume in catalog.volumes()? {
        if volume["role"] != "archive" {
            continue;
        }
        let id = text(&volume, "id");
        for copy in catalog.json_rows(
            "SELECT json_object('job',job_id,'path',relative_path,'sha',sha256,
                'to',json_extract(payload,'$.destination'),'bytes',json_extract(payload,'$.bytes'))
             FROM copies WHERE volume_id=?",
            [id],
        )? {
            let key = (
                text(&copy, "job").to_owned(),
                text(&copy, "path").to_owned(),
            );
            let destination = text(&copy, "to");
            if let Some(bytes) = copy["bytes"].as_u64() {
                for name in [base_name(&key.1), base_name(destination)] {
                    found
                        .by_name
                        .entry((name.to_owned(), bytes))
                        .or_default()
                        .insert(key.clone());
                }
            }
            found
                .by_place
                .insert((id.to_owned(), destination.to_owned()), key.clone());
            found.sha.insert(key.clone(), text(&copy, "sha").to_owned());
            found.place.insert(key.clone(), destination.to_owned());
            found.name.insert(key, base_name(destination).to_owned());
        }
    }
    Ok(found)
}

impl Archive {
    /// The one backed-up file with this name and size. Two different ones are nobody's.
    pub(crate) fn only(&self, name: &str, bytes: u64) -> Option<&Key> {
        let keys = self.by_name.get(&(name.to_owned(), bytes))?;
        let first = keys.first()?;
        keys.iter()
            .all(|key| self.sha[key] == self.sha[first])
            .then_some(first)
    }
}

/// A transcript nüün copied to MEDIA.
struct Kept {
    volume: String,
    target: String,
}

/// One transcript of a video, wherever it is: the same one in the cache and in MEDIA is one.
struct Version {
    /// What it is, not where: backing it up, or clearing the cache afterwards, changes nothing here.
    id: Value,
    /// When it was transcribed.
    stored: u64,
    cache: Option<PathBuf>,
    media: Option<Kept>,
}

/// A place in the cache, with what tells one transcript from another written there later.
fn version_id(place: &str, transcript: &Value) -> Value {
    json!([place, transcript["bytes"], transcript["modified_ms"]])
}

/// The place of a listed transcript inside the cache, written the same on every system.
pub(crate) fn cache_place(root: &Path, entry: &Value) -> String {
    Path::new(text(entry, "path"))
        .strip_prefix(root)
        .map(|rest| {
            rest.components()
                .map(|part| part.as_os_str().to_string_lossy())
                .collect::<Vec<_>>()
                .join("/")
        })
        .unwrap_or_default()
}

/// The receipts of the transcripts nüün copied to MEDIA, the oldest first.
pub(crate) fn receipts(catalog: &Catalog) -> Result<Vec<Value>> {
    let mut receipts = catalog.json_rows(
        "SELECT value FROM metadata WHERE key LIKE 'data-receipt:%'",
        [],
    )?;
    receipts.retain(|r| r["kind"] == "clipper_transcripts");
    receipts.sort_by(|a, b| text(a, "created_at").cmp(text(b, "created_at")));
    Ok(receipts)
}

fn kept(
    catalog: &Catalog,
    archive: &Archive,
    sources: &mut BTreeMap<Key, Vec<Version>>,
) -> Result<()> {
    for receipt in &receipts(catalog)? {
        let volume = text(receipt, "volume_id");
        for file in receipt["files"].as_array().into_iter().flatten() {
            if file["format"] != "transcript.json" {
                continue;
            }
            let place = (
                volume.to_owned(),
                text(file, "member_destination").to_owned(),
            );
            let job = catalog
                .json_rows(
                    "SELECT json_quote(job_id) FROM assets WHERE id=?",
                    [text(file, "asset_id")],
                )?
                .into_iter()
                .next();
            // By its asset first: the file may have been renamed in the backup since.
            let key = job
                .and_then(|job| Some((job.as_str()?.to_owned(), text(file, "member").to_owned())))
                .filter(|key| archive.name.contains_key(key))
                .or_else(|| archive.by_place.get(&place).cloned())
                // Kept before its video was in the catalog.
                .or_else(|| {
                    let cache = &file["cache"];
                    archive
                        .only(text(cache, "source_name"), cache["source_bytes"].as_u64()?)
                        .cloned()
                });
            let Some(key) = key else {
                continue;
            };
            let cache = &file["cache"];
            let (id, stored) = match cache["place"].as_str() {
                Some(place) => (
                    version_id(
                        place,
                        &json!({"bytes": file["bytes"], "modified_ms": cache["modified_ms"]}),
                    ),
                    cache["stored_ms"].as_u64().unwrap_or_default(),
                ),
                // From a project: when it was copied is the nearest there is to when it was made.
                None => (
                    json!(["project", file["sha256"]]),
                    nu9ve_items::instant(text(receipt, "created_at"))
                        .map_or(0, |(at, _)| at.max(0) as u64 * 1000),
                ),
            };
            let media = Some(Kept {
                volume: volume.to_owned(),
                target: text(file, "target").to_owned(),
            });
            let versions = sources.entry(key).or_default();
            // Copied to a project's place more than once: the last receipt says where it is.
            if cache["place"].is_null() {
                versions.retain(|v| v.id[0] != "project");
            }
            match versions.iter_mut().find(|v| v.id == id) {
                Some(same) => same.media = media,
                None => versions.push(Version {
                    id,
                    stored,
                    cache: None,
                    media,
                }),
            }
        }
    }
    Ok(())
}

/// Clipper's answer to `library transcripts-cached`, checked before any of its paths is opened.
pub(crate) fn cached_entries(report: Value) -> Result<Vec<Value>> {
    let invalid = || {
        Error::new(
            "clipper_invalid",
            "Lista de transcripciones de Clipper desconocida",
        )
    };
    let root = Path::new(text(&report, "root"));
    if report["schema"] != "clipper-transcript-cache/1" || !root.is_absolute() {
        return Err(invalid());
    }
    let entries = report["entries"].as_array().ok_or_else(invalid)?;
    for entry in entries {
        let path = Path::new(text(entry, "path"));
        let inside = path.strip_prefix(root).is_ok_and(|rest| {
            rest.components()
                .all(|part| matches!(part, std::path::Component::Normal(_)))
        });
        if !inside || !entry["source_name"].is_string() || !entry["stored_ms"].is_u64() {
            return Err(invalid());
        }
    }
    Ok(entries.clone())
}

// MARK: Reading a transcript

pub(crate) struct Line {
    pub(crate) from: f64,
    to: f64,
    pub(crate) text: String,
}

pub(crate) struct Transcript {
    pub(crate) lines: Vec<Line>,
    duration: Option<f64>,
}

fn clean(text: &str) -> String {
    text.split(|c: char| c.is_whitespace() || c.is_control())
        .filter(|part| !part.is_empty())
        .collect::<Vec<_>>()
        .join(" ")
}

/// Its lines, or nothing when it cannot be read.
pub(crate) fn transcript(path: &Path) -> Option<Transcript> {
    let meta = std::fs::symlink_metadata(path).ok()?;
    if !meta.is_file() || meta.len() > MAX_TRANSCRIPT {
        return None;
    }
    let data: Value = serde_json::from_slice(&std::fs::read(path).ok()?).ok()?;
    let mut lines: Vec<Line> = data["segments"]
        .as_array()?
        .iter()
        .filter_map(|segment| {
            let from = segment["start"].as_f64()?.max(0.0);
            Some(Line {
                from,
                to: segment["end"].as_f64().unwrap_or(from).max(from),
                text: clean(text(segment, "text")),
            })
        })
        .filter(|line| !line.text.is_empty())
        .take(LINES as usize - 1)
        .collect();
    // An engine without times still said something.
    if lines.is_empty() {
        let whole = clean(text(&data, "text"));
        if !whole.is_empty() {
            lines.push(Line {
                from: 0.0,
                to: 0.0,
                text: whole,
            });
        }
    }
    Some(Transcript {
        lines,
        duration: data["duration"].as_f64().filter(|d| *d > 0.0),
    })
}

/// How many words were spoken, as Clipper counts them (`words` in its list): a sound, «[música]» or «(risas)», is not
/// one.
fn spoken_words(lines: &[Line]) -> usize {
    let (mut count, mut sound, mut word) = (0, None, false);
    let said: Vec<&str> = lines.iter().map(|l| l.text.as_str()).collect();
    let said = said.join(" ");
    for (at, c) in said.char_indices() {
        match sound {
            Some(close) if c == close => sound = None,
            Some(_) => {}
            None => match c {
                '(' if said[at..].contains(')') => (sound, word) = (Some(')'), false),
                '[' if said[at..].contains(']') => (sound, word) = (Some(']'), false),
                _ if c.is_whitespace() => word = false,
                _ if c.is_alphanumeric() && !word => {
                    word = true;
                    count += 1;
                }
                _ => {}
            },
        }
    }
    count
}

/// Which transcript of a video is searched, of the ones that could be read: the last one where someone speaks, unless
/// another heard clearly more (30 % more words, and five). Without speech in any, the last one with something written.
fn best(mut read: Vec<(u64, Transcript)>) -> Option<Transcript> {
    read.sort_by_key(|(stored, _)| std::cmp::Reverse(*stored));
    let words: Vec<usize> = read.iter().map(|(_, t)| spoken_words(&t.lines)).collect();
    let last = words
        .iter()
        .position(|n| *n > 0)
        .or_else(|| read.iter().position(|(_, t)| !t.lines.is_empty()))
        .unwrap_or_default();
    let most = (0..words.len()).rev().max_by_key(|n| words[*n])?;
    let fuller = words[most] * 10 >= words[last] * 13 && words[most] >= words[last] + 5;
    Some(read.swap_remove(if fuller { most } else { last }).1)
}

fn put_lines(db: &Connection, clip: i64, lines: &[Line]) -> rusqlite::Result<()> {
    let mut insert =
        db.prepare_cached("INSERT INTO lines(rowid,text,pair,from_s,to_s) VALUES(?,?,?,?,?)")?;
    for (n, line) in lines.iter().enumerate() {
        let pair = match lines.get(n + 1) {
            Some(next) => format!("{} {}", line.text, next.text),
            None => line.text.clone(),
        };
        insert.execute((
            clip * LINES + n as i64,
            &line.text,
            pair,
            line.from,
            line.to,
        ))?;
    }
    Ok(())
}

// MARK: speech_refresh

/// The `speech_refresh` method: reads what is new or changed, and forgets what is gone. With Clipper or MEDIA out of
/// reach, what was already indexed stays.
pub fn refresh(home: &Path, backend: Option<&dyn Backend>) -> Result<Value> {
    let catalog = Catalog::open(home)?;
    refresh_with(home, backend, &catalog, || {
        let command = Integrations::read(&catalog)?.clipper_executable()?;
        invoke_clipper(&command, &["transcripts-cached"], CLIPPER_TIMEOUT, None)
    })
}

struct Old {
    id: i64,
    origin: String,
    stamp: String,
}

fn refresh_with(
    home: &Path,
    backend: Option<&dyn Backend>,
    catalog: &Catalog,
    ask: impl Fn() -> Result<Value>,
) -> Result<Value> {
    let _lock = operation_lock(
        home,
        "speech.lock",
        "speech_busy",
        "Ya se está leyendo lo dicho",
    )?;
    let archive = archive(catalog)?;
    let mut sources: BTreeMap<Key, Vec<Version>> = BTreeMap::new();
    kept(catalog, &archive, &mut sources)?;
    // Without a backup there is nothing to link, and Clipper is not asked.
    let mut clipper = "none";
    let mut unmatched = 0;
    let mut unsaved = None;
    if !archive.name.is_empty() {
        let answer = ask().and_then(|report| {
            let root = PathBuf::from(text(&report, "root"));
            Ok((root, cached_entries(report)?))
        });
        match answer {
            Ok((root, entries)) => {
                clipper = "ok";
                unsaved = Some(crate::speech_backup::unsaved(catalog, &root, &entries)?);
                for entry in entries {
                    let key = entry["source_bytes"]
                        .as_u64()
                        .and_then(|bytes| archive.only(text(&entry, "source_name"), bytes));
                    match key {
                        Some(key) => {
                            let id = version_id(&cache_place(&root, &entry), &entry);
                            let versions = sources.entry(key.clone()).or_default();
                            let path = Some(PathBuf::from(text(&entry, "path")));
                            match versions.iter_mut().find(|v| v.id == id) {
                                Some(same) => same.cache = path,
                                None => versions.push(Version {
                                    id,
                                    stored: entry["stored_ms"].as_u64().unwrap_or_default(),
                                    cache: path,
                                    media: None,
                                }),
                            }
                        }
                        None => unmatched += 1,
                    }
                }
            }
            Err(error) if error.code == "clipper_unavailable" => clipper = "unavailable",
            Err(_) => clipper = "failed",
        }
    }

    let mut db = writable(home)?;
    let mut old: BTreeMap<Key, Old> = {
        let mut statement = db
            .prepare("SELECT job_id,member,id,origin,stamp FROM clips")
            .map_err(index_error)?;
        let rows = statement
            .query_map([], |r| {
                Ok((
                    (r.get(0)?, r.get(1)?),
                    Old {
                        id: r.get(2)?,
                        origin: r.get(3)?,
                        stamp: r.get(4)?,
                    },
                ))
            })
            .map_err(index_error)?;
        rows.collect::<rusqlite::Result<_>>().map_err(index_error)?
    };
    let cached = backend.map(Cached::new);
    let mut roots: HashMap<String, Option<PathBuf>> = HashMap::new();
    let mut root = |id: &str| -> Option<PathBuf> {
        roots
            .entry(id.to_owned())
            .or_insert_with(|| {
                let volume = catalog.volume(id).ok()?;
                volumes::online(cached.as_ref()?, &volume)?;
                Some(PathBuf::from(text(&volume, "root")))
            })
            .clone()
    };
    let mut fresh: Vec<(Key, String, &str, String, Transcript)> = Vec::new();
    let (mut unreadable, mut offline) = (0, 0);
    for (key, found) in &sources {
        let Some(asset) = asset_of(catalog, key)? else {
            continue;
        };
        let before = old.get(key);
        // Clipper did not say what it has: what was read with its list is better than MEDIA alone.
        if clipper != "ok" && before.is_some_and(|b| b.origin == "cache") {
            old.remove(key);
            continue;
        }
        let mut ids: Vec<String> = found.iter().map(|v| v.id.to_string()).collect();
        ids.sort();
        let whole = format!("said:{}", digest(&json!(ids)));
        if before.is_some_and(|b| b.stamp == whole) {
            old.remove(key);
            continue;
        }
        // What cannot be reached now is read when its disk is back: until then the stamp says it is not all.
        let mut away = Vec::new();
        let mut places = Vec::new();
        for version in found {
            let place = match (&version.cache, &version.media) {
                (Some(path), _) => Some(path.clone()),
                (None, Some(kept)) => root(&kept.volume).map(|root| root.join(&kept.target)),
                (None, None) => None,
            };
            match place {
                Some(path) => places.push((version, path)),
                None => away.push(version.id.to_string()),
            }
        }
        away.sort();
        offline += usize::from(!away.is_empty());
        let stamp = if away.is_empty() {
            whole
        } else {
            format!("part:{}", digest(&json!([ids, away])))
        };
        // Nothing within reach, or nothing else than the last time: what was indexed stays.
        if places.is_empty() || before.is_some_and(|b| b.stamp == stamp) {
            old.remove(key);
            continue;
        }
        let mut read = Vec::new();
        for (version, path) in places {
            match transcript(&path) {
                Some(one) => read.push((version.stored, one)),
                None => unreadable += 1,
            }
        }
        // One without a word is remembered too, not to read it every time.
        match best(read) {
            Some(chosen) => {
                let origin = if found.iter().any(|v| v.cache.is_some()) {
                    "cache"
                } else {
                    "media"
                };
                fresh.push((key.clone(), asset, origin, stamp, chosen));
            }
            None => {
                old.remove(key);
            }
        }
    }
    // What is left in `old` changed or is gone. Clipper not answering is not a reason to forget its part.
    if clipper != "ok" && !archive.name.is_empty() {
        let changed: BTreeSet<&Key> = fresh.iter().map(|(key, ..)| key).collect();
        old.retain(|key, one| {
            changed.contains(key) || one.origin != "cache" || !archive.name.contains_key(key)
        });
    }

    let (added, mut removed) = (fresh.len(), old.len());
    let write = db.transaction().map_err(index_error)?;
    (|| -> rusqlite::Result<()> {
        for one in old.values() {
            write.execute(
                "DELETE FROM lines WHERE rowid BETWEEN ? AND ?",
                (one.id * LINES, (one.id + 1) * LINES - 1),
            )?;
            write.execute("DELETE FROM clips WHERE id=?", [one.id])?;
        }
        for (key, asset, origin, stamp, read) in &fresh {
            if old.contains_key(key) {
                removed -= 1;
            }
            write.execute(
                "INSERT INTO clips(job_id,member,asset_id,name,duration,origin,stamp,lines) VALUES(?,?,?,?,?,?,?,?)",
                (&key.0, &key.1, asset, &archive.name[key], read.duration, origin, stamp, read.lines.len() as i64),
            )?;
            put_lines(&write, write.last_insert_rowid(), &read.lines)?;
        }
        for (key, value) in [("indexed_at", nu9ve_time::now_utc()), ("clipper", clipper.to_owned())] {
            write.execute("INSERT OR REPLACE INTO meta VALUES(?,?)", (key, value))?;
        }
        // Clipper not answering changes nothing of what was only in its cache.
        if let Some(unsaved) = &unsaved {
            write.execute("INSERT OR REPLACE INTO meta VALUES('unsaved',?)", [unsaved.to_string()])?;
        }
        Ok(())
    })()
    .map_err(index_error)?;
    write.commit().map_err(index_error)?;
    Ok(
        json!({"read": added, "removed": removed, "clipper": clipper, "unmatched": unmatched,
        "unreadable": unreadable, "offline": offline, "unsaved": unsaved}),
    )
}

/// The asset that holds a backed-up file; a file of no asset has no project to show.
pub(crate) fn asset_of(catalog: &Catalog, key: &Key) -> Result<Option<String>> {
    Ok(catalog
        .json_rows("SELECT payload FROM assets WHERE job_id=?", [&key.0])?
        .into_iter()
        .find(|asset| {
            asset["paths"]
                .as_array()
                .is_some_and(|paths| paths.iter().any(|p| p == key.1.as_str()))
        })
        .map(|asset| text(&asset, "id").to_owned()))
}

// MARK: speech_search

struct Query {
    /// Every word, and each quoted phrase as it is written.
    all: String,
    /// Any of its words.
    any: String,
    several: bool,
}

/// What a person types, as FTS5 reads it: words match from their beginning («batería» finds «baterías»), quotes
/// match exactly, and nothing typed is an operator. `None` when there is not enough to look for.
fn query(typed: &str) -> Result<Option<Query>> {
    require(
        typed.chars().count() <= MAX_QUERY,
        "invalid_params",
        "La búsqueda es demasiado larga",
    )?;
    let (mut all, mut any) = (Vec::new(), Vec::new());
    let (mut letters, mut words) = (0, 0);
    let plain = typed.replace(['“', '”', '«', '»'], "\"");
    for (n, piece) in plain.split('"').enumerate() {
        let found: Vec<&str> = piece
            .split_whitespace()
            .filter(|w| w.chars().any(char::is_alphanumeric))
            .collect();
        letters += piece.chars().filter(|c| c.is_alphanumeric()).count();
        words += found.len();
        if found.is_empty() {
            continue;
        }
        if n % 2 == 1 {
            all.push(format!("\"{}\"", found.join(" ")));
            any.extend(found.iter().map(|w| format!("\"{w}\"")));
        } else {
            for word in found {
                let term = if word.chars().count() < 3 {
                    format!("\"{word}\"")
                } else {
                    format!("\"{word}\"*")
                };
                all.push(term.clone());
                any.push(term);
            }
        }
    }
    require(
        words <= MAX_TERMS,
        "invalid_params",
        "La búsqueda es demasiado larga",
    )?;
    Ok((letters >= 2).then(|| Query {
        all: all.join(" AND "),
        any: any.join(" OR "),
        several: words > 1,
    }))
}

/// A marked line as `[text, is a match]` pieces.
fn parts(marked: &str) -> Value {
    let mut parts = Vec::new();
    for (n, piece) in marked.split([OPEN, CLOSE]).enumerate() {
        if !piece.is_empty() {
            parts.push(json!([piece, n % 2 == 1]));
        }
    }
    json!(parts)
}

struct Hit {
    line: i64,
    from: f64,
    to: f64,
    parts: Value,
}

/// The lines that match, by clip. Words may be in one line or across it and the next.
fn hits(db: &Connection, query: &Query) -> Result<BTreeMap<i64, Vec<Hit>>> {
    let run = |expression: String, column: usize| -> rusqlite::Result<BTreeMap<i64, Hit>> {
        let mut statement = db.prepare(&format!(
            "SELECT rowid,highlight(lines,{column},char(2),char(3)),from_s,to_s FROM lines WHERE lines MATCH ?"
        ))?;
        let rows = statement.query_map([expression], |r| {
            let row: i64 = r.get(0)?;
            Ok((
                row,
                Hit {
                    line: row % LINES,
                    from: r.get(2)?,
                    to: r.get(3)?,
                    parts: parts(&r.get::<_, String>(1)?),
                },
            ))
        })?;
        rows.collect()
    };
    let mut found = run(format!("text : ({})", query.all), 0).map_err(index_error)?;
    if query.several {
        let across = run(
            format!("pair : ({}) AND text : ({})", query.all, query.any),
            1,
        )
        .map_err(index_error)?;
        let direct: BTreeSet<i64> = found.keys().copied().collect();
        for (row, hit) in across {
            // The next line may have it all by itself.
            if !direct.contains(&row) && !direct.contains(&(row + 1)) {
                found.insert(row, hit);
            }
        }
    }
    let mut clips: BTreeMap<i64, Vec<Hit>> = BTreeMap::new();
    for (row, hit) in found {
        clips.entry(row / LINES).or_default().push(hit);
    }
    Ok(clips)
}

fn hits_json(hits: Vec<Hit>, timed: bool) -> (Value, usize) {
    let total = hits.len();
    let rows: Vec<Value> = hits
        .into_iter()
        .take(MAX_HITS)
        .map(|h| {
            let time = |s: f64| if timed { json!(s) } else { Value::Null };
            json!({"line": h.line, "start": time(h.from), "end": time(h.to), "parts": h.parts})
        })
        .collect();
    (json!(rows), total)
}

struct Clip {
    id: i64,
    name: String,
    duration: Option<f64>,
    asset: Value,
}

/// The indexed videos with something said, with what the catalog says of them now.
fn clips(catalog: &Catalog, db: &Connection) -> Result<Vec<Clip>> {
    let mut statement = db
        .prepare("SELECT id,name,duration,asset_id FROM clips WHERE lines>0")
        .map_err(index_error)?;
    let rows = statement
        .query_map([], |r| {
            Ok((r.get(0)?, r.get(1)?, r.get(2)?, r.get::<_, String>(3)?))
        })
        .map_err(index_error)?;
    let mut found = Vec::new();
    for row in rows {
        let (id, name, duration, asset) = row.map_err(index_error)?;
        // A video taken out of the catalog is not shown, even before the index is read again.
        if let Some(asset) = catalog
            .json_rows("SELECT payload FROM assets WHERE id=?", [&asset])?
            .into_iter()
            .next()
        {
            found.push(Clip {
                id,
                name,
                duration,
                asset,
            });
        }
    }
    Ok(found)
}

/// The notes with text, and an index of them that lasts one question.
fn notes(catalog: &Catalog, items: &Path) -> Result<(Vec<Value>, Connection)> {
    let inbox = crate::items::inbox(Some(catalog), items, &json!({"kind": ["note", "idea"]}))?;
    let rows: Vec<Value> = inbox["items"]
        .as_array()
        .into_iter()
        .flatten()
        .filter(|n| !clean(text(n, "text")).is_empty())
        .cloned()
        .collect();
    let db = Connection::open_in_memory().map_err(index_error)?;
    db.execute_batch(LINES_TABLE).map_err(index_error)?;
    for (n, note) in rows.iter().enumerate() {
        let lines: Vec<Line> = text(note, "text")
            .lines()
            .map(clean)
            .filter(|l| !l.is_empty())
            .take(LINES as usize - 1)
            .map(|text| Line {
                from: 0.0,
                to: 0.0,
                text,
            })
            .collect();
        put_lines(&db, n as i64, &lines).map_err(index_error)?;
    }
    Ok((rows, db))
}

/// The `speech_search` method: `q`, and the filters `kind` (`video` or `note`), `project` and `from`/`to` (seconds
/// since the epoch). Answers the videos and notes where it was said, the latest first, and how much there is to
/// search, so that finding nothing can be understood.
pub fn search(home: &Path, items: &Path, params: &Value) -> Result<Value> {
    let catalog = Catalog::open(home)?;
    let kind = text(params, "kind");
    require(
        ["", "video", "note"].contains(&kind),
        "invalid_params",
        "Invalid kind",
    )?;
    let project = text(params, "project");
    let (from, to) = (params["from"].as_f64(), params["to"].as_f64());
    let wanted = query(text(params, "q"))?;
    let db = open(home)?;
    let videos = match &db {
        Some(db) => clips(&catalog, db)?,
        None => Vec::new(),
    };
    let (notes, notes_index) = notes(&catalog, items)?;
    let mut projects = BTreeSet::new();
    let mut groups: Vec<(Option<i64>, Value)> = Vec::new();
    let mut total = 0;
    let fits = |name: &str, at: Option<i64>| {
        let at = at.map(|at| at as f64);
        (project.is_empty() || name == project)
            && from.is_none_or(|from| at.is_some_and(|at| at >= from))
            && to.is_none_or(|to| at.is_some_and(|at| at <= to))
    };
    let mut said = match (&db, &wanted) {
        (Some(db), Some(wanted)) if kind != "note" => hits(db, wanted)?,
        _ => BTreeMap::new(),
    };
    for clip in &videos {
        let name = text(&clip.asset, "project");
        projects.insert(name.to_owned());
        let Some(found) = said.remove(&clip.id) else {
            continue;
        };
        let at = crate::days::recorded_at(&clip.asset);
        if !fits(name, at) {
            continue;
        }
        let (hits, count) = hits_json(found, true);
        total += count;
        groups.push((
            at,
            json!({"kind": "video", "clip": clip.id, "asset_id": clip.asset["id"], "name": clip.name, "project": name,
                "camera": clip.asset["camera"], "at": at, "duration": clip.duration, "hits": hits, "count": count}),
        ));
    }
    let mut noted = match &wanted {
        Some(wanted) if kind != "video" => hits(&notes_index, wanted)?,
        _ => BTreeMap::new(),
    };
    for (n, note) in notes.iter().enumerate() {
        let name = text(note, "project");
        projects.insert(name.to_owned());
        let Some(found) = noted.remove(&(n as i64)) else {
            continue;
        };
        let at = note["created_at"]
            .as_str()
            .and_then(nu9ve_items::instant)
            .map(|(at, _)| at);
        if !fits(name, at) {
            continue;
        }
        let (hits, count) = hits_json(found, false);
        total += count;
        groups.push((
            at,
            json!({"kind": "note", "app": note["app"], "id": note["id"], "name": note["title"], "project": name,
                "voice": note["voice"], "text": note["text"], "at": at, "hits": hits, "count": count}),
        ));
    }
    groups.sort_by_key(|(at, _)| std::cmp::Reverse(*at));
    projects.remove("");
    let found = groups.len();
    let meta = |key: &str| -> Option<String> {
        db.as_ref()?
            .query_row("SELECT value FROM meta WHERE key=?", [key], |r| r.get(0))
            .optional()
            .ok()?
    };
    Ok(json!({
        "searched": wanted.is_some(),
        "groups": groups.into_iter().take(MAX_GROUPS).map(|(_, g)| g).collect::<Vec<_>>(),
        "found": found, "hits": total, "projects": projects,
        "videos": videos.len(), "notes": notes.len(),
        "seconds": videos.iter().filter_map(|c| c.duration).sum::<f64>(),
        "indexed_at": meta("indexed_at"), "clipper": meta("clipper"),
        "unsaved": meta("unsaved").and_then(|v| serde_json::from_str::<Value>(&v).ok()),
    }))
}

// MARK: speech_lines

/// The `speech_lines` method: everything said in one video, and where the video is. `path` is null when no connected
/// disk has it; `volumes` then says which ones do.
pub fn lines(home: &Path, backend: &dyn Backend, params: &Value) -> Result<Value> {
    let gone = || {
        Error::new(
            "unknown_clip",
            "Ese video ya no está en el índice; busca de nuevo",
        )
    };
    let id = params["clip"].as_i64().ok_or_else(gone)?;
    let db = open(home)?.ok_or_else(gone)?;
    let (member, asset): (String, String) = db
        .query_row("SELECT member,asset_id FROM clips WHERE id=?", [id], |r| {
            Ok((r.get(0)?, r.get(1)?))
        })
        .optional()
        .map_err(index_error)?
        .ok_or_else(gone)?;
    let mut statement = db
        .prepare(
            "SELECT rowid,text,from_s,to_s FROM lines WHERE rowid BETWEEN ? AND ? ORDER BY rowid",
        )
        .map_err(index_error)?;
    let rows = statement
        .query_map((id * LINES, (id + 1) * LINES - 1), |r| {
            Ok(
                json!({"line": r.get::<_, i64>(0)? % LINES, "text": r.get::<_, String>(1)?,
                "start": r.get::<_, f64>(2)?, "end": r.get::<_, f64>(3)?}),
            )
        })
        .map_err(index_error)?;
    let lines: Vec<Value> = rows.collect::<rusqlite::Result<_>>().map_err(index_error)?;
    let found = crate::reads::resolve(&Catalog::open(home)?, backend, &json!({"asset_id": asset}))?;
    let mut path = Value::Null;
    let mut volumes = Vec::new();
    for location in found["locations"].as_array().into_iter().flatten() {
        volumes.push(location["volume"].clone());
        let file = location["files"]
            .as_array()
            .into_iter()
            .flatten()
            .find(|f| f["path"] == member.as_str());
        // The disk may be connected and the copy gone from it.
        if let Some(local) = file.and_then(|f| f["local_path"].as_str())
            && path.is_null()
            && location["online"] == true
            && Path::new(local).is_file()
        {
            path = json!(local);
        }
    }
    Ok(json!({"clip": id, "asset_id": asset, "lines": lines, "path": path, "volumes": volumes}))
}

#[cfg(test)]
pub(crate) mod tests {
    use super::*;
    use crate::catalog::WritableCatalog;
    use crate::volumes::test_backend::{Setup, setup};

    pub(crate) const DAY: i64 = 86_400;
    /// 2026-10-01T18:00:00Z.
    pub(crate) const FIRST: i64 = 1_790_877_600;

    pub(crate) struct World {
        pub(crate) s: Setup,
        pub(crate) cache: PathBuf,
        pub(crate) items: PathBuf,
    }

    impl World {
        pub(crate) fn new() -> Self {
            let s = setup();
            let base = s.home.parent().unwrap().to_path_buf();
            let (cache, items) = (base.join("clipper"), base.join("items"));
            std::fs::create_dir_all(&cache).unwrap();
            std::fs::create_dir_all(&items).unwrap();
            Self { s, cache, items }
        }

        pub(crate) fn sql(&self, sql: &str, params: impl rusqlite::Params) {
            let writer = WritableCatalog::open(&self.s.home).unwrap();
            writer.db().execute(sql, params).unwrap();
        }

        /// A video backed up in MEDIA, the `day`th day, filed as `name` with an underscore before.
        pub(crate) fn video(&self, id: &str, name: &str, bytes: u64, project: &str, day: i64) {
            let member = format!("DCIM/{name}");
            let job = format!("job-{id}");
            self.sql(
                "INSERT INTO jobs VALUES(?1,?1,'{}','completed',NULL,'t','t')",
                [&job],
            );
            let at = format!("2026-10-{:02}T18:00:00Z", day + 1);
            self.sql(
                "INSERT INTO assets VALUES(?,?,?)",
                (
                    id,
                    &job,
                    json!({"id": id, "job_id": job, "paths": [member], "project": project, "camera": "gopro",
                        "kind": "video", "capture_time": {"captured_at_absolute": at}})
                    .to_string(),
                ),
            );
            self.sql(
                "INSERT INTO copies VALUES(?,'id-MEDIA',?,?,?)",
                (
                    &job,
                    &member,
                    format!("sha-{id}"),
                    json!({"path": member, "destination": format!("001_raw/{id}/_{name}"), "bytes": bytes}).to_string(),
                ),
            );
        }

        /// A transcript in Clipper's cache: its row of the list.
        pub(crate) fn cached(
            &self,
            place: &str,
            name: &str,
            bytes: u64,
            stored: u64,
            lines: &[&str],
        ) -> Value {
            let path = self.cache.join(format!("{place}.transcript.json"));
            let data = spoken(lines);
            std::fs::write(&path, &data).unwrap();
            json!({"path": path, "bytes": data.len(), "modified_ms": stored, "stored_ms": stored,
                "source_name": name, "source_bytes": bytes})
        }

        pub(crate) fn list(&self, entries: &[Value]) -> Value {
            json!({"schema": "clipper-transcript-cache/1", "root": self.cache, "entries": entries, "skipped": 0})
        }

        pub(crate) fn refresh(&self, answer: Result<Value>) -> Value {
            let catalog = Catalog::open(&self.s.home).unwrap();
            let answer = std::cell::RefCell::new(Some(answer));
            refresh_with(&self.s.home, Some(&self.s.backend), &catalog, || {
                answer.borrow_mut().take().unwrap()
            })
            .unwrap()
        }

        pub(crate) fn ask(&self, params: Value) -> Value {
            search(&self.s.home, &self.items, &params).unwrap()
        }

        pub(crate) fn names(&self, q: &str) -> Vec<String> {
            self.ask(json!({"q": q}))["groups"]
                .as_array()
                .unwrap()
                .iter()
                .map(|g| text(g, "name").to_owned())
                .collect()
        }
    }

    /// Each line lasts five seconds.
    pub(crate) fn spoken(lines: &[&str]) -> String {
        let segments: Vec<Value> = lines
            .iter()
            .enumerate()
            .map(|(n, line)| json!({"id": n, "start": n * 5, "end": n * 5 + 5, "text": line}))
            .collect();
        json!({"duration": lines.len() * 5, "text": lines.join(" "), "segments": segments})
            .to_string()
    }

    pub(crate) fn offline() -> Result<Value> {
        Err(Error::new("clipper_unavailable", "fixture offline"))
    }

    #[test]
    fn finds_words_without_accents_and_across_two_lines() {
        let w = World::new();
        w.video("a", "uno.mp4", 10, "cine", 0);
        w.video("b", "dos.mp4", 20, "viaje", 1);
        let list = [
            w.cached(
                "a",
                "uno.mp4",
                10,
                1,
                &["Traje la Batería de", "la cámara y otra", "más tarde"],
            ),
            w.cached("b", "_dos.mp4", 20, 1, &["Sin baterías no hay cámara"]),
        ];
        let done = w.refresh(Ok(w.list(&list)));
        assert_eq!(
            (&done["read"], &done["clipper"], &done["unmatched"]),
            (&json!(2), &json!("ok"), &json!(0))
        );
        // The latest first, by its beginning and without accents or capitals.
        assert_eq!(w.names("bateria"), ["_dos.mp4", "_uno.mp4"]);
        assert_eq!(w.names("CÁMARA"), ["_dos.mp4", "_uno.mp4"]);
        // Said across two lines: one hit, at the first of them, with both words marked.
        let across = w.ask(json!({"q": "bateria camara", "project": "cine"}));
        let group = &across["groups"][0];
        assert_eq!((&across["found"], &across["hits"]), (&json!(1), &json!(1)));
        assert_eq!((&group["count"], &group["at"]), (&json!(1), &json!(FIRST)));
        assert_eq!(group["hits"][0]["start"], 0.0);
        assert_eq!(
            group["hits"][0]["parts"],
            json!([
                ["Traje la ", false],
                ["Batería", true],
                [" de la ", false],
                ["cámara", true],
                [" y otra", false]
            ])
        );
        // The words are too far apart.
        assert!(w.names("traje tarde").is_empty());
        // A phrase is exact, across lines too, and its words are whole.
        assert_eq!(w.names("\"batería de la cámara\""), ["_uno.mp4"]);
        assert!(w.names("«cámara la»").is_empty());
        assert_eq!(w.names("“baterias”"), ["_dos.mp4"]);
        assert_eq!(across["projects"], json!(["cine", "viaje"]));
        assert_eq!(
            (&across["videos"], &across["seconds"]),
            (&json!(2), &json!(20.0))
        );
    }

    #[test]
    fn what_is_typed_is_never_an_operator() {
        let w = World::new();
        w.video("a", "uno.mp4", 10, "cine", 0);
        w.refresh(Ok(w.list(&[w.cached(
            "a",
            "uno.mp4",
            10,
            1,
            &["hola and adiós or nada"],
        )])));
        for q in [
            "hola AND",
            "NOT",
            "a* OR",
            "text:hola",
            "(hola",
            "hola\"",
            "\"",
            "^hola",
            "{hola}",
            "hola + -adiós",
            "NEAR(hola adiós)",
            "''; DROP TABLE lines",
            "%_\\",
            "\u{2}hola\u{3}",
        ] {
            search(&w.s.home, &w.items, &json!({"q": q})).unwrap();
        }
        assert_eq!(w.names("hola AND"), ["_uno.mp4"]);
        assert_eq!(w.names("(hola"), ["_uno.mp4"]);
        for q in ["", " ", "a", "?!"] {
            let empty = w.ask(json!({"q": q}));
            assert_eq!(
                (&empty["searched"], &empty["found"], &empty["videos"]),
                (&json!(false), &json!(0), &json!(1)),
                "{q}"
            );
        }
        for q in ["hola ".repeat(41), "a ".repeat(13)] {
            let error = search(&w.s.home, &w.items, &json!({"q": q})).unwrap_err();
            assert_eq!(error.code, "invalid_params");
        }
    }

    #[test]
    fn a_cached_transcript_needs_exactly_one_backed_up_file() {
        let w = World::new();
        w.video("a", "clip.mp4", 10, "cine", 0);
        w.video("b", "clip.mp4", 10, "viaje", 1);
        w.video("c", "clip.mp4", 11, "viaje", 2);
        let list = [
            w.cached("x", "clip.mp4", 10, 1, &["ambiguo"]),
            w.cached("y", "clip.mp4", 11, 1, &["claro"]),
            w.cached("z", "clip.mp4", 12, 1, &["ajeno"]),
        ];
        assert_eq!(w.refresh(Ok(w.list(&list)))["unmatched"], 2);
        assert!(w.names("ambiguo").is_empty() && w.names("ajeno").is_empty());
        assert_eq!(w.ask(json!({"q": "claro"}))["groups"][0]["asset_id"], "c");
        // The same file backed up twice is one video.
        w.sql("UPDATE copies SET sha256='sha-a' WHERE job_id='job-b'", []);
        assert_eq!(w.refresh(Ok(w.list(&list)))["unmatched"], 1);
        assert_eq!(w.names("ambiguo").len(), 1);
    }

    #[test]
    fn the_last_one_with_text_wins_and_only_what_changed_is_read() {
        let w = World::new();
        w.video("a", "uno.mp4", 10, "cine", 0);
        let old = w.cached("old", "uno.mp4", 10, 1, &["primera versión"]);
        let new = w.cached("new", "uno.mp4", 10, 2, &["segunda versión"]);
        let empty = w.cached("empty", "uno.mp4", 10, 3, &[]);
        let list = w.list(&[old.clone(), empty, new]);
        assert_eq!(w.refresh(Ok(list.clone()))["read"], 1);
        assert!(w.names("primera").is_empty());
        assert_eq!(w.names("segunda"), ["_uno.mp4"]);
        let again = w.refresh(Ok(list));
        assert_eq!((&again["read"], &again["removed"]), (&json!(0), &json!(0)));
        // Without Clipper, what it said stays; when it says it is gone, it goes.
        let without = w.refresh(offline());
        assert_eq!(
            (&without["clipper"], &without["removed"]),
            (&json!("unavailable"), &json!(0))
        );
        assert_eq!(w.names("segunda"), ["_uno.mp4"]);
        assert_eq!(w.refresh(Ok(w.list(&[old])))["read"], 1);
        assert_eq!(w.names("primera"), ["_uno.mp4"]);
        assert!(w.names("segunda").is_empty());
        assert_eq!(w.refresh(Ok(w.list(&[])))["removed"], 1);
        assert_eq!(w.ask(json!({"q": "primera"}))["videos"], 0);
    }

    #[test]
    fn the_last_one_wins_wherever_it_is_and_stays_with_its_disk_away() {
        let mut w = World::new();
        w.video("a", "uno.mp4", 10, "cine", 0);
        let target = "004_datos/clipper/uno.transcript.json";
        let receipt = |sha: &str| {
            json!({"kind": "clipper_transcripts", "created_at": "2026-10-02T00:00:00Z", "volume_id": "id-MEDIA", "files": [
                {"asset_id": "a", "member": "DCIM/uno.mp4", "member_destination": "001_raw/a/_uno.mp4",
                 "format": "transcript.json", "sha256": sha, "target": target},
                {"asset_id": "a", "member": "DCIM/uno.mp4", "member_destination": "001_raw/a/_uno.mp4",
                 "format": "srt", "sha256": "x", "target": "004_datos/clipper/uno.srt"}]})
            .to_string()
        };
        let path = w.s.archive.join(target);
        std::fs::create_dir_all(path.parent().unwrap()).unwrap();
        std::fs::write(&path, spoken(&["lo guardado"])).unwrap();
        w.sql(
            "INSERT INTO metadata VALUES('data-receipt:1',?)",
            [receipt("s1")],
        );
        let before = w.cached("a", "uno.mp4", 10, 9, &["lo anterior"]);
        assert_eq!(
            w.refresh(Ok(w.list(std::slice::from_ref(&before))))["read"],
            1
        );
        assert_eq!(w.names("guardado"), ["_uno.mp4"]);
        assert!(w.names("anterior").is_empty());
        let away = crate::volumes::normalize(&w.s.archive);
        w.s.backend.offline.insert(away.clone());
        assert_eq!(w.refresh(offline())["removed"], 0);
        assert_eq!(w.names("guardado"), ["_uno.mp4"]);
        // The video is read with its disk away, which is named.
        let clip = w.ask(json!({"q": "guardado"}))["groups"][0]["clip"].clone();
        let read = lines(&w.s.home, &w.s.backend, &json!({"clip": clip})).unwrap();
        assert_eq!(
            (&read["path"], &read["volumes"], &read["lines"][0]["text"]),
            (&Value::Null, &json!(["MEDIA"]), &json!("lo guardado"))
        );
        // Another one in MEDIA that cannot be read yet: Clipper's serves meanwhile, and is not read again.
        w.sql(
            "UPDATE metadata SET value=? WHERE key='data-receipt:1'",
            [receipt("s2")],
        );
        let list = w.list(std::slice::from_ref(&before));
        let meanwhile = w.refresh(Ok(list.clone()));
        assert_eq!(
            (&meanwhile["offline"], &meanwhile["read"]),
            (&json!(1), &json!(1))
        );
        assert_eq!(w.names("anterior"), ["_uno.mp4"]);
        assert_eq!(w.refresh(Ok(list.clone()))["read"], 0);
        w.s.backend.offline.remove(&away);
        assert_eq!(w.refresh(Ok(list))["read"], 1);
        assert_eq!(w.names("guardado"), ["_uno.mp4"]);
        // Transcribed again afterwards: having one in MEDIA does not hide it.
        let after = w.cached("b", "uno.mp4", 10, FIRST as u64 * 2000, &["lo de después"]);
        w.refresh(Ok(w.list(&[before, after])));
        assert_eq!(w.names("después"), ["_uno.mp4"]);
        // Without Clipper's list, what was read with it is not replaced by the one in MEDIA.
        assert_eq!(w.refresh(offline())["read"], 0);
        assert_eq!(w.names("después"), ["_uno.mp4"]);
    }

    #[test]
    fn one_that_heard_clearly_more_wins_over_the_last() {
        let pick = |versions: &[(u64, &[&str])]| {
            let read = versions
                .iter()
                .map(|(stored, said)| {
                    let lines = said.iter().map(|text| Line {
                        from: 0.0,
                        to: 0.0,
                        text: (*text).to_owned(),
                    });
                    let one = Transcript {
                        lines: lines.collect(),
                        duration: None,
                    };
                    (*stored, one)
                })
                .collect();
            best(read).map(|t| t.lines.first().map(|l| l.text.clone()).unwrap_or_default())
        };
        let ten = "uno dos tres cuatro cinco seis siete ocho nueve diez";
        // Five more, and more than 30 %: the older one.
        assert_eq!(
            pick(&[(2, &["a b c d e"]), (1, &[ten])]).as_deref(),
            Some(ten)
        );
        // Four more is not enough, nor is a sound a word.
        assert_eq!(
            pick(&[(2, &["a b c d e f"]), (1, &[ten])]).as_deref(),
            Some("a b c d e f")
        );
        assert_eq!(
            pick(&[
                (2, &["(viento fuerte que no deja oír nada)"]),
                (1, &["hola"])
            ])
            .as_deref(),
            Some("hola")
        );
        // Nobody speaks in any: the last with something written; and nothing at all is remembered as that.
        assert_eq!(
            pick(&[(3, &[]), (2, &["[música]"]), (1, &["(risas)"])]).as_deref(),
            Some("[música]")
        );
        assert_eq!(pick(&[(1, &[])]).as_deref(), Some(""));
        assert_eq!(pick(&[]), None);
    }

    #[test]
    fn lines_give_the_video_only_when_the_file_is_there() {
        let w = World::new();
        w.video("a", "uno.mp4", 10, "cine", 0);
        w.refresh(Ok(w.list(&[w.cached(
            "a",
            "uno.mp4",
            10,
            1,
            &["una", "dos"],
        )])));
        let clip = w.ask(json!({"q": "dos"}))["groups"][0]["clip"].clone();
        let read = || lines(&w.s.home, &w.s.backend, &json!({"clip": clip})).unwrap();
        assert_eq!(read()["path"], Value::Null);
        let video = w.s.archive.join("001_raw/a/_uno.mp4");
        std::fs::create_dir_all(video.parent().unwrap()).unwrap();
        std::fs::write(&video, "video").unwrap();
        let found = read();
        assert_eq!(Path::new(text(&found, "path")), video);
        assert_eq!(
            found["lines"][1],
            json!({"line": 1, "text": "dos", "start": 5.0, "end": 10.0})
        );
        let gone = lines(&w.s.home, &w.s.backend, &json!({"clip": 99})).unwrap_err();
        assert_eq!(gone.code, "unknown_clip");
    }

    #[test]
    fn notes_are_searched_as_they_are_now_and_filters_apply_to_both() {
        let w = World::new();
        w.video("a", "uno.mp4", 10, "cine", 0);
        w.refresh(Ok(w.list(&[w.cached(
            "a",
            "uno.mp4",
            10,
            1,
            &["idea del humo"],
        )])));
        let saved = crate::items::save_item(
            &w.s.home,
            &w.items,
            &json!({"text": "Título\nuna escena con HUMO", "kind": "idea"}),
        )
        .unwrap();
        let both = w.ask(json!({"q": "humo"}));
        assert_eq!((&both["found"], &both["notes"]), (&json!(2), &json!(1)));
        let note = w.ask(json!({"q": "humo", "kind": "note"}));
        assert_eq!(note["found"], 1);
        let note = &note["groups"][0];
        assert_eq!(note["id"], saved["item"]["id"]);
        assert_eq!(
            (&note["hits"][0]["line"], &note["hits"][0]["start"]),
            (&json!(1), &Value::Null)
        );
        let count = |params: Value| w.ask(params)["found"].clone();
        assert_eq!(count(json!({"q": "humo", "kind": "video"})), 1);
        assert_eq!(count(json!({"q": "humo", "project": "cine"})), 1);
        assert_eq!(
            count(json!({"q": "humo", "from": FIRST - DAY, "to": FIRST + DAY, "kind": "video"})),
            1
        );
        assert_eq!(
            count(json!({"q": "humo", "from": FIRST + 1, "kind": "video"})),
            0
        );
        assert_eq!(
            search(&w.s.home, &w.items, &json!({"q": "humo", "kind": "x"}))
                .unwrap_err()
                .code,
            "invalid_params"
        );
    }

    #[test]
    fn nothing_yet_and_a_damaged_index_are_not_errors() {
        let w = World::new();
        let nothing = w.ask(json!({"q": "hola"}));
        assert_eq!(
            (
                &nothing["videos"],
                &nothing["indexed_at"],
                &nothing["found"]
            ),
            (&json!(0), &Value::Null, &json!(0))
        );
        assert!(!w.s.home.join(FILE).exists());
        // Without a backup Clipper is not asked: this answer would be an error.
        assert_eq!(w.refresh(offline())["clipper"], "none");
        w.video("a", "uno.mp4", 10, "cine", 0);
        std::fs::write(w.s.home.join(FILE), "roto").unwrap();
        assert_eq!(w.ask(json!({"q": "hola"}))["videos"], 0);
        let list = w.list(&[w.cached("a", "uno.mp4", 10, 1, &["hola"])]);
        assert_eq!(w.refresh(Ok(list))["read"], 1);
        assert_eq!(w.names("hola"), ["_uno.mp4"]);
    }

    #[test]
    fn a_list_that_points_outside_the_cache_is_refused_whole() {
        let w = World::new();
        w.video("a", "uno.mp4", 10, "cine", 0);
        let good = w.cached("a", "uno.mp4", 10, 1, &["hola"]);
        for path in [
            w.s.home.join("catalog.sqlite3"),
            w.cache.join("../state/catalog.sqlite3"),
        ] {
            let mut bad = good.clone();
            bad["path"] = json!(path);
            assert_eq!(
                w.refresh(Ok(w.list(&[good.clone(), bad])))["clipper"],
                "failed"
            );
            assert!(w.names("hola").is_empty());
        }
        let mut other = w.list(&[good]);
        other["schema"] = json!("clipper-transcript-cache/2");
        assert_eq!(w.refresh(Ok(other))["clipper"], "failed");
    }

    #[cfg(unix)]
    #[test]
    fn a_linked_index_is_refused() {
        let w = World::new();
        std::os::unix::fs::symlink(w.s.home.join("catalog.sqlite3"), w.s.home.join(FILE)).unwrap();
        let error = search(&w.s.home, &w.items, &json!({"q": "hola"})).unwrap_err();
        assert_eq!(error.code, "unsafe_state");
    }
}
