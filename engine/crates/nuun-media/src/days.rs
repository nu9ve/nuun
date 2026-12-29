//! Jornadas: what was recorded in one outing, together (docs/features/day-and-search.md §1). Read only: the catalog's
//! backed-up material, the devyat sessions and notes not decided yet, and the clips of the card the app already read.
//! It never opens a disk or a card by itself; `day_previews` does, for the few files the person asked to see.

use crate::catalog::Catalog;
use crate::day_projects::DayProjects;
use nu9ve_json::{Error, Result};
use nu9ve_time::DateTime;
use serde_json::{Map, Value, json};
use std::collections::{BTreeMap, BTreeSet, HashSet};
use std::path::Path;

/// A longer silence starts another outing, even within the same day.
const OUTING_GAP: i64 = 6 * 3600;
/// What one source kept recording for the same project, with pauses up to this, is one block.
const BLOCK_GAP: i64 = 30 * 60;
/// A note this near an outing belongs to it; farther away it does not make one of its own.
const NOTE_REACH: i64 = 2 * 3600;
/// Before 2001 a camera's clock was never set.
const FIRST_MOMENT: i64 = 978_307_200;
const MAX_PREVIEWS: usize = 12;

const SOURCES: [&str; 7] = [
    "camera", "drone", "360", "audio", "stalker", "other", "note",
];

/// Which lane a camera family goes in.
fn lane(camera: &str, kind: &str) -> &'static str {
    match camera {
        "dji-drone" => "drone",
        "insta360" | "dji-360" => "360",
        "h6" => "audio",
        _ if kind == "file" || kind == "other" => "other",
        _ => "camera",
    }
}

#[derive(Clone)]
struct Event {
    /// Position in `SOURCES`.
    source: usize,
    start: i64,
    end: i64,
    project: String,
    country: String,
    /// `saved` (in the catalog: never assigned here), `session` (devyat, not backed up), `note` or `card`.
    state: &'static str,
    /// Its time says no zone, so it was read as this machine's.
    floating: bool,
    /// Asks for a project: a note already reviewed without one does not.
    waiting: bool,
    title: String,
    /// The project its own manifest proposes.
    hint: Value,
    /// Where it goes in its block: the list's name and what identifies it.
    list: &'static str,
    id: Value,
}

struct Moment {
    at: i64,
    floating: bool,
}

/// An instant a person could have recorded at, or nothing: a clock never set or in the future says no time.
fn moment(text: &str, latest: i64) -> Option<Moment> {
    let parsed = DateTime::fromisoformat(&text.replace('Z', "+00:00"))?;
    let at = parsed.astimezone().timestamp()?;
    (FIRST_MOMENT..=latest).contains(&at).then_some(Moment {
        at,
        floating: parsed.offset.is_none(),
    })
}

fn day(at: i64) -> String {
    let text = DateTime::fromtimestamp(at as f64).astimezone().isoformat();
    text.get(..10).unwrap_or_default().to_owned()
}

/// The date devyat writes in a session's folder (`…2026-12-20_18-05-33…`), for one whose manifest has none.
fn moment_in_name(text: &str, latest: i64) -> Option<Moment> {
    let bytes = text.as_bytes();
    const SHAPE: &[u8] = b"0000-00-00_00-00-00";
    let start = bytes.windows(SHAPE.len()).position(|w| {
        w.iter().zip(SHAPE).all(|(b, s)| match s {
            b'0' => b.is_ascii_digit(),
            _ => b == s,
        })
    })?;
    let found = text.get(start..start + SHAPE.len())?;
    let (date, time) = found.split_once('_')?;
    moment(&format!("{date}T{}", time.replace('-', ":")), latest)
}

/// When a backed-up asset was recorded, as far as it says.
fn asset_moment(asset: &Value, latest: i64) -> Option<Moment> {
    let time = &asset["capture_time"];
    let when = [&time["captured_at_absolute"], &time["original"]]
        .into_iter()
        .find_map(|v| moment(v.as_str()?, latest));
    if when.is_some() || asset["kind"] != "stalker_session" {
        return when;
    }
    [&asset["bundle"], &asset["source"]]
        .into_iter()
        .chain(asset["paths"].as_array().into_iter().flatten())
        .find_map(|v| moment_in_name(v.as_str()?, latest))
}

/// The same instant for other views of the catalog (speech.rs), in seconds since the epoch.
pub(crate) fn recorded_at(asset: &Value) -> Option<i64> {
    let latest = now();
    asset_moment(asset, latest).map(|m| m.at)
}

fn text(value: &Value) -> String {
    value.as_str().unwrap_or_default().trim().to_owned()
}

/// A project typed in a note or for the card, as it will be saved: the same one written two ways is one.
fn project_name(value: &Value) -> String {
    let typed = text(value);
    crate::rules::slug(&typed).unwrap_or(typed)
}

fn file_name(path: &str) -> &str {
    path.rsplit(['/', '\\']).next().unwrap_or_default()
}

/// To compare: a card and a disk may write the same name in another case.
fn base_name(path: &str) -> String {
    file_name(path).to_lowercase()
}

struct Material {
    events: Vec<Event>,
    /// Backed-up things without a usable time.
    no_time: usize,
    sessions: HashSet<String>,
    /// `(file name, instant)` of what is already backed up, to know it again on a card.
    known: HashSet<(String, i64)>,
}

/// How long each session lasted, by the libraries this machine read. The backup itself does not say it.
fn lengths(catalog: &Catalog, sessions: &BTreeMap<String, Value>) -> Result<BTreeMap<String, i64>> {
    let mut found = BTreeMap::new();
    for index in catalog.json_rows(
        "SELECT value FROM metadata WHERE key LIKE 'capture-index:%'",
        [],
    )? {
        for entry in index.as_object().into_iter().flat_map(|o| o.values()) {
            found.insert(text(&entry["session_id"]).to_lowercase(), seconds(entry));
        }
    }
    found.extend(sessions.iter().map(|(id, s)| (id.clone(), seconds(s))));
    Ok(found)
}

fn saved(catalog: &Catalog, lengths: &BTreeMap<String, i64>, latest: i64) -> Result<Material> {
    let mut found = Material {
        events: Vec::new(),
        no_time: 0,
        sessions: HashSet::new(),
        known: HashSet::new(),
    };
    // A delivery is an export: nobody recorded it that day.
    for asset in catalog.json_rows(
        "SELECT payload FROM assets WHERE json_extract(payload,'$.kind')<>'delivery'",
        [],
    )? {
        let stalker = asset["kind"] == "stalker_session";
        let session = text(&asset["session_id"]).to_lowercase();
        if stalker {
            found.sessions.insert(session.clone());
        }
        let Some(when) = asset_moment(&asset, latest) else {
            found.no_time += 1;
            continue;
        };
        for path in asset["paths"].as_array().into_iter().flatten() {
            found
                .known
                .insert((base_name(path.as_str().unwrap_or_default()), when.at));
        }
        let source = if stalker {
            "stalker"
        } else {
            lane(&text(&asset["camera"]), &text(&asset["kind"]))
        };
        let length = lengths.get(&session).filter(|_| stalker).copied();
        found.events.push(Event {
            source: position(source),
            start: when.at,
            end: when.at + length.unwrap_or(0),
            project: text(&asset["project"]),
            country: text(&asset["country"]),
            state: "saved",
            floating: when.floating,
            waiting: false,
            title: String::new(),
            hint: Value::Null,
            list: "assets",
            id: asset["id"].clone(),
        });
    }
    Ok(found)
}

fn position(source: &str) -> usize {
    SOURCES.iter().position(|s| *s == source).unwrap_or(0)
}

fn seconds(session: &Value) -> i64 {
    session["duration_seconds"]
        .as_f64()
        .filter(|s| (0.0..=864_000.0).contains(s))
        .unwrap_or(0.0) as i64
}

/// The finished sessions of the devyat libraries that no backup has.
fn pending(sessions: &BTreeMap<String, Value>, saved: &HashSet<String>, latest: i64) -> Vec<Event> {
    let mut events = Vec::new();
    for (id, session) in sessions {
        if session["status"] != "completed" || session["archived"] == true || saved.contains(id) {
            continue;
        }
        let when = [&session["created_at_local"], &session["created_at"]]
            .into_iter()
            .find_map(|v| moment(v.as_str()?, latest));
        let Some(when) = when else { continue };
        let project = text(&session["tag"]["name"]);
        events.push(Event {
            source: position("stalker"),
            start: when.at,
            end: when.at + seconds(session),
            waiting: project.is_empty(),
            country: text(&session["tag"]["country"]),
            project,
            state: "session",
            floating: when.floating,
            title: file_name(session["path"].as_str().unwrap_or_default()).to_owned(),
            hint: session["project_hint"].clone(),
            list: "sessions",
            id: json!({"session_id": session["session_id"], "path": session["path"], "tag": session["tag"]}),
        });
    }
    events
}

fn notes(catalog: &Catalog, root: &Path, latest: i64) -> Result<Vec<Event>> {
    let page = crate::items::inbox(Some(catalog), root, &json!({"kind": ["note", "idea"]}))?;
    let mut events = Vec::new();
    for item in page["items"].as_array().into_iter().flatten() {
        if item["review"] == "discarded" {
            continue;
        }
        // On a phone it was said before it got here.
        let when = [&item["body"]["captured_at"], &item["created_at"]]
            .into_iter()
            .find_map(|v| moment(v.as_str()?, latest));
        let Some(when) = when else { continue };
        let project = project_name(&item["project"]);
        let words = [&item["title"], &item["text"]]
            .into_iter()
            .map(text)
            .find(|t| !t.is_empty())
            .unwrap_or_default();
        events.push(Event {
            source: position("note"),
            start: when.at,
            end: when.at,
            waiting: project.is_empty() && item["review"] == "pending",
            project,
            country: String::new(),
            state: "note",
            floating: when.floating,
            title: words
                .lines()
                .next()
                .unwrap_or_default()
                .chars()
                .take(160)
                .collect(),
            hint: Value::Null,
            list: "notes",
            id: json!({"app": item["app"], "id": item["id"]}),
        });
    }
    Ok(events)
}

struct Card {
    events: Vec<Event>,
    no_time: usize,
    /// Clips the backup already has under the same name and time: they show once, as saved.
    already: usize,
}

/// The card's clips as the app read them: `[{id, created_at, camera, kind, path, project}]`.
fn card(units: &Value, known: &HashSet<(String, i64)>, latest: i64) -> Result<Card> {
    let mut found = Card {
        events: Vec::new(),
        no_time: 0,
        already: 0,
    };
    let units = match units {
        Value::Null => return Ok(found),
        Value::Array(units) => units,
        _ => return Err(Error::new("invalid_params", "Invalid card")),
    };
    for unit in units {
        let id = unit["id"]
            .as_str()
            .filter(|id| !id.is_empty())
            .ok_or_else(|| Error::new("invalid_params", "A card clip needs its id"))?;
        let Some(when) = unit["created_at"].as_str().and_then(|t| moment(t, latest)) else {
            found.no_time += 1;
            continue;
        };
        let name = base_name(unit["path"].as_str().unwrap_or_default());
        if known.contains(&(name, when.at)) {
            found.already += 1;
            continue;
        }
        let project = project_name(&unit["project"]);
        found.events.push(Event {
            source: position(lane(&text(&unit["camera"]), &text(&unit["kind"]))),
            start: when.at,
            end: when.at,
            waiting: project.is_empty(),
            project,
            country: String::new(),
            state: "card",
            floating: when.floating,
            title: String::new(),
            hint: Value::Null,
            list: "units",
            id: json!(id),
        });
    }
    Ok(found)
}

/// Splits what was recorded where it stopped for longer than `OUTING_GAP`, then hands each note to its nearest one.
fn outings(mut events: Vec<Event>, notes: Vec<Event>) -> Vec<Vec<Event>> {
    events.sort_by_key(|e| (e.start, e.source));
    let mut found: Vec<(i64, i64, Vec<Event>)> = Vec::new();
    for event in events {
        match found.last_mut() {
            Some((_, end, list)) if event.start - *end <= OUTING_GAP => {
                *end = (*end).max(event.end);
                list.push(event);
            }
            _ => found.push((event.start, event.end, vec![event])),
        }
    }
    for note in notes {
        let nearest = found
            .iter_mut()
            .map(|o| ((o.0 - note.start).max(note.start - o.1).max(0), o))
            .min_by_key(|(away, _)| *away);
        if let Some((away, outing)) = nearest
            && away <= NOTE_REACH
        {
            outing.2.push(note);
        }
    }
    found.into_iter().map(|o| o.2).collect()
}

struct Block {
    first: Event,
    end: i64,
    floating: bool,
    waiting: bool,
    ids: Vec<Value>,
}

/// One block per stretch of a source, a project and a state. A devyat session is always a block of its own.
fn blocks(events: &[Event]) -> Vec<Block> {
    let mut ordered: Vec<&Event> = events.iter().collect();
    ordered.sort_by_key(|e| (e.source, e.start));
    let mut found: Vec<Block> = Vec::new();
    for event in ordered {
        let session = SOURCES[event.source] == "stalker";
        let same = found.iter_mut().rev().find(|b| {
            !session
                && b.first.source == event.source
                && b.first.state == event.state
                && b.first.project == event.project
                && event.start - b.end <= BLOCK_GAP
        });
        match same {
            Some(block) => {
                block.end = block.end.max(event.end);
                block.floating |= event.floating;
                block.waiting |= event.waiting;
                block.ids.push(event.id.clone());
            }
            None => found.push(Block {
                first: event.clone(),
                end: event.end,
                floating: event.floating,
                waiting: event.waiting,
                ids: vec![event.id.clone()],
            }),
        }
    }
    found
}

/// The project a block without one may be of: what its manifest says, then the devyat session of that hour (the rule
/// of Ingreso), then the nearest block of the outing. Two just as near suggest nothing.
fn suggestion(block: &Block, all: &[Block], days: &DayProjects) -> Value {
    if block.first.state == "saved" || !block.first.project.is_empty() {
        return Value::Null;
    }
    let hint = text(&block.first.hint["name"]);
    if !hint.is_empty() {
        return json!({"name": hint, "country": block.first.hint["country"], "from": "manifest", "minutes": 0});
    }
    if let Some(found) = days.suggest_at(block.first.start) {
        return json!({"name": found["name"], "country": found["country"], "from": "stalker", "minutes": found["minutes"]});
    }
    let mut near: Vec<(i64, &Block)> = all
        .iter()
        .filter(|b| !b.first.project.is_empty())
        .map(|b| {
            let away = (b.first.start - block.end).max(block.first.start - b.end);
            (away.max(0), b)
        })
        .collect();
    near.sort_by_key(|(away, _)| *away);
    let Some((away, best)) = near.first() else {
        return Value::Null;
    };
    if near
        .iter()
        .any(|(other, b)| other == away && b.first.project != best.first.project)
    {
        return Value::Null;
    }
    json!({"name": best.first.project, "country": best.first.country, "from": SOURCES[best.first.source], "minutes": away / 60})
}

fn view(events: &[Event], days: &DayProjects) -> Value {
    let blocks = blocks(events);
    let recorded = || events.iter().filter(|e| e.state != "note");
    let start = recorded().map(|e| e.start).min().unwrap_or_default();
    let end = recorded().map(|e| e.end).max().unwrap_or(start);
    let sources: BTreeSet<usize> = events.iter().map(|e| e.source).collect();
    let projects: BTreeSet<&str> = events
        .iter()
        .map(|e| e.project.as_str())
        .filter(|p| !p.is_empty())
        .collect();
    let rows: Vec<Value> = blocks
        .iter()
        .map(|b| {
            let mut row = Map::new();
            row.insert("source".into(), json!(SOURCES[b.first.source]));
            row.insert("state".into(), json!(b.first.state));
            row.insert("start".into(), json!(b.first.start));
            row.insert("end".into(), json!(b.end));
            row.insert("count".into(), json!(b.ids.len()));
            row.insert("project".into(), json!(b.first.project));
            row.insert("country".into(), json!(b.first.country));
            row.insert("floating".into(), json!(b.floating));
            row.insert("waiting".into(), json!(b.waiting));
            row.insert("title".into(), json!(b.first.title));
            row.insert("suggestion".into(), suggestion(b, &blocks, days));
            row.insert(b.first.list.into(), json!(b.ids));
            Value::Object(row)
        })
        .collect();
    json!({
        "id": start.to_string(), "day": day(start), "start": start, "end": end,
        "sources": sources.iter().map(|s| SOURCES[*s]).collect::<Vec<_>>(),
        "projects": projects, "waiting": blocks.iter().filter(|b| b.waiting).count(), "blocks": rows,
    })
}

/// The `days` method: `{outings: [{id, day, start, end, sources, projects, waiting, blocks}], no_time, card}`, the
/// latest first, with times in seconds since the epoch. `override`: the devyat library chosen in the app; `card`: the
/// clips of the card it already read; `nearby_sessions`: as in `discover`.
pub fn days(catalog: &Catalog, root: &Path, params: &Value) -> Result<Value> {
    let libraries = crate::captures::capture_libraries(catalog, params)?;
    of(catalog, &libraries["sessions"], root, params, now())
}

fn now() -> i64 {
    DateTime::fromisoformat(&nu9ve_time::now_utc())
        .and_then(|d| d.timestamp())
        .unwrap_or(i64::MAX / 2)
}

fn of(catalog: &Catalog, sessions: &Value, root: &Path, params: &Value, now: i64) -> Result<Value> {
    let latest = now.saturating_add(24 * 3600);
    let sessions: BTreeMap<String, Value> = sessions
        .as_array()
        .into_iter()
        .flatten()
        .map(|s| (text(&s["session_id"]).to_lowercase(), s.clone()))
        .filter(|(id, _)| !id.is_empty())
        .collect();
    let mut material = saved(catalog, &lengths(catalog, &sessions)?, latest)?;
    let card = card(&params["card"], &material.known, latest)?;
    material
        .events
        .extend(pending(&sessions, &material.sessions, latest));
    material.events.extend(card.events);
    let suggest = DayProjects::load(catalog, &params["nearby_sessions"])?;
    let mut found: Vec<Value> = outings(material.events, notes(catalog, root, latest)?)
        .iter()
        .map(|events| view(events, &suggest))
        .collect();
    found.reverse();
    Ok(json!({
        "outings": found, "no_time": material.no_time,
        "card": {"no_time": card.no_time, "already": card.already},
    }))
}

/// The `day_previews` method: one file to look at for each asset, from a connected disk that has it.
/// `[{asset_id, path}]`, with `path` null when no connected disk does.
pub fn previews(
    catalog: &Catalog,
    backend: &dyn crate::volumes::Backend,
    params: &Value,
) -> Result<Value> {
    let ids = params["assets"]
        .as_array()
        .filter(|ids| ids.len() <= MAX_PREVIEWS)
        .ok_or_else(|| Error::new("invalid_params", "Up to 12 assets"))?;
    let mut rows = Vec::new();
    for id in ids {
        let found = crate::reads::resolve(catalog, backend, &json!({"asset_id": id}))?;
        let path = found["locations"]
            .as_array()
            .into_iter()
            .flatten()
            .filter(|l| l["online"] == true)
            .find_map(|l| preview_file(&l["files"]));
        rows.push(json!({"asset_id": id, "path": path}));
    }
    Ok(json!(rows))
}

/// The lightest file that shows what it is: a photo, else a video, else a raw.
fn preview_file(files: &Value) -> Option<String> {
    const ORDER: [&[&str]; 3] = [
        &["jpg", "jpeg", "insp", "png", "heic"],
        &["lrv", "mp4", "mov", "mpg", "mts", "insv"],
        &["dng", "cr2", "cr3", "arw"],
    ];
    let paths: Vec<&str> = files
        .as_array()?
        .iter()
        .filter_map(|f| f["local_path"].as_str())
        .filter(|p| !p.to_lowercase().contains("/thmbnl/"))
        .collect();
    ORDER.iter().find_map(|kinds| {
        let found = paths.iter().find(|p| {
            let extension = p.rsplit('.').next().unwrap_or_default().to_lowercase();
            kinds.contains(&extension.as_str())
        })?;
        Some((*found).to_owned())
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::catalog::WritableCatalog;

    // Times without a zone are this machine's, so these tests answer the same in any.
    fn at(text: &str) -> i64 {
        moment(text, i64::MAX).unwrap().at
    }

    fn later() -> i64 {
        at("2027-01-01T00:00:00")
    }

    struct Fixture {
        dir: tempfile::TempDir,
        assets: usize,
    }

    impl Fixture {
        fn new() -> Self {
            let dir = tempfile::tempdir().unwrap();
            drop(WritableCatalog::open(dir.path()).unwrap());
            Self { dir, assets: 0 }
        }
        fn asset(&mut self, payload: Value) {
            self.assets += 1;
            let id = format!("a{}", self.assets);
            let mut value = json!({"id": id, "job_id": "J", "kind": "camera_bundle", "camera": "sony", "project": "taller",
                "country": "mx", "paths": [format!("CLIP/C{:04}.MP4", self.assets)], "bundle": null, "session_id": null});
            for (key, field) in payload.as_object().unwrap() {
                value[key] = field.clone();
            }
            rusqlite::Connection::open(self.dir.path().join("catalog.sqlite3"))
                .unwrap()
                .execute(
                    "INSERT INTO assets VALUES(?,'J',?)",
                    [&id, &value.to_string()],
                )
                .unwrap();
        }
        fn clip(&mut self, time: &str, project: &str) {
            self.asset(json!({"capture_time": {"original": time}, "project": project}));
        }
        fn read(&self, sessions: Value, params: Value) -> Value {
            let catalog = Catalog::open(self.dir.path()).unwrap();
            let items = self.dir.path().join("items");
            of(&catalog, &sessions, &items, &params, later()).unwrap()
        }
        fn note(&self, time: &str) -> String {
            let items = self.dir.path().join("items");
            let saved = crate::items::save_item(
                self.dir.path(),
                &items,
                &json!({"text": "una nota\ny más"}),
            )
            .unwrap();
            let id = saved["item"]["id"].as_str().unwrap().to_owned();
            // The engine always writes now: the fixture moves it to the day it needs.
            let index = items.join("nuun/index.json");
            let mut doc: Value =
                serde_json::from_str(&std::fs::read_to_string(&index).unwrap()).unwrap();
            let utc = DateTime::fromtimestamp_utc(at(time) as f64).isoformat();
            for item in doc["items"].as_array_mut().unwrap() {
                if item["id"] == id.as_str() {
                    item["created_at"] = json!(format!("{}.000Z", &utc[..19]));
                }
            }
            std::fs::write(&index, doc.to_string()).unwrap();
            id
        }
    }

    fn session(id: &str, start: &str, seconds: u64) -> Value {
        json!({"session_id": id, "path": format!("/lib/{id}.stalker"), "status": "completed", "archived": false,
            "created_at_local": start, "duration_seconds": seconds, "tag": {}, "project_hint": {}})
    }

    #[test]
    fn an_outing_goes_past_midnight_and_a_long_silence_starts_another() {
        let mut f = Fixture::new();
        f.clip("2026-12-19T21:40:00", "taller");
        f.clip("2026-12-20T01:15:00", "taller");
        f.clip("2026-12-20T09:00:00", "taller");
        let found = f.read(json!([]), json!({}));
        let outings = found["outings"].as_array().unwrap();
        assert_eq!(outings.len(), 2);
        // The latest first; the one that crossed midnight stays in the day it began.
        assert_eq!(outings[0]["day"], "2026-12-20");
        assert_eq!(outings[1]["day"], "2026-12-19");
        assert_eq!(outings[1]["end"], at("2026-12-20T01:15:00"));
        // Hours apart: two blocks, both saved, with nothing to assign or suggest.
        assert_eq!(outings[1]["blocks"].as_array().unwrap().len(), 2);
        assert_eq!(outings[1]["waiting"], 0);
        assert_eq!(outings[1]["blocks"][0]["suggestion"], Value::Null);
    }

    #[test]
    fn a_block_is_one_source_one_project_and_short_pauses() {
        let mut f = Fixture::new();
        f.clip("2026-12-19T16:00:00", "taller");
        f.clip("2026-12-19T16:05:00", "mercado");
        f.clip("2026-12-19T16:20:00", "taller");
        f.clip("2026-12-19T16:51:00", "taller");
        f.asset(
            json!({"camera": "dji-drone", "capture_time": {"original": "2026-12-19T16:10:00"}}),
        );
        f.asset(json!({"camera": "h6", "capture_time": {"captured_at_absolute": "2026-12-19T23:00:00Z"}}));
        let found = f.read(json!([]), json!({}));
        let outing = &found["outings"]
            .as_array()
            .unwrap()
            .iter()
            .find(|o| o["blocks"].as_array().unwrap().len() > 2)
            .unwrap();
        let of = |source: &str| -> Vec<(i64, String, bool)> {
            outing["blocks"]
                .as_array()
                .unwrap()
                .iter()
                .filter(|b| b["source"] == source)
                .map(|b| {
                    (
                        b["count"].as_i64().unwrap(),
                        text(&b["project"]),
                        b["floating"] == true,
                    )
                })
                .collect()
        };
        assert_eq!(
            of("camera"),
            [
                (2, "taller".into(), true),
                (1, "mercado".into(), true),
                (1, "taller".into(), true)
            ]
        );
        assert_eq!(of("drone"), [(1, "taller".into(), true)]);
        assert_eq!(outing["projects"], json!(["mercado", "taller"]));
    }

    #[test]
    fn what_has_no_time_is_counted_and_an_export_is_not_of_the_day() {
        let mut f = Fixture::new();
        f.asset(json!({"kind": "file", "capture_time": null}));
        f.clip("1980-01-01T00:00:00", "taller");
        f.clip("2031-01-01T00:00:00", "taller");
        f.asset(json!({"kind": "delivery", "capture_time": null}));
        f.asset(json!({"kind": "delivery", "capture_time": {"original": "2026-12-19T16:00:00"}}));
        let found = f.read(json!([]), json!({}));
        assert_eq!(
            (
                found["no_time"].as_u64(),
                found["outings"].as_array().unwrap().len()
            ),
            (Some(3), 0)
        );
    }

    #[test]
    fn a_session_shows_once_and_its_name_gives_the_date_its_manifest_lacks() {
        let mut f = Fixture::new();
        let kind = "stalker_session";
        f.asset(json!({"kind": kind, "camera": "generic", "session_id": "S1", "capture_time": {"original": "2026-12-19T17:00:00"}}));
        f.asset(
            json!({"kind": kind, "camera": "generic", "session_id": "S2", "capture_time": null,
            "source": "/x/Stalker_2026-12-19_18-30-00.stalker"}),
        );
        WritableCatalog::open(f.dir.path())
            .unwrap()
            .set(
                "capture-index:/old",
                &json!({"/old/x": {"session_id": "S2", "duration_seconds": 300.0}}),
            )
            .unwrap();
        let mut done = session("s4", "2026-12-19T20:00:00", 60);
        done["archived"] = json!(true);
        let mut recording = session("s5", "2026-12-19T20:00:00", 60);
        recording["status"] = json!("recording");
        let found = f.read(
            json!([
                session("s1", "2026-12-19T17:00:00", 1800),
                session("s3", "2026-12-19T19:00:00", 600),
                done,
                recording
            ]),
            json!({}),
        );
        let blocks = found["outings"][0]["blocks"].as_array().unwrap();
        let states: Vec<_> = blocks
            .iter()
            .map(|b| (b["state"].as_str().unwrap(), b["end"].as_i64().unwrap()))
            .collect();
        assert_eq!(
            states,
            [
                // Their length is the library's, connected or read before: the backup does not say it.
                ("saved", at("2026-12-19T17:30:00")),
                ("saved", at("2026-12-19T18:35:00")),
                ("session", at("2026-12-19T19:10:00")),
            ]
        );
        assert_eq!(found["outings"][0]["waiting"], 1);
        assert_eq!(blocks[2]["sessions"][0]["session_id"], "s3");
        assert_eq!(found["no_time"], 0);
    }

    #[test]
    fn what_has_no_project_takes_the_nearest_one_and_a_tie_suggests_nothing() {
        let mut f = Fixture::new();
        f.clip("2026-12-19T16:00:00", "taller");
        f.clip("2026-12-19T20:00:00", "mercado");
        let mut hinted = session("s2", "2026-12-19T19:55:00", 0);
        hinted["project_hint"] = json!({"name": "del bundle", "country": "jp"});
        let found = f.read(
            json!([
                session("s1", "2026-12-19T19:00:00", 0),
                hinted,
                session("s3", "2026-12-19T18:00:00", 0)
            ]),
            json!({}),
        );
        let of = |id: &str| {
            found["outings"][0]["blocks"]
                .as_array()
                .unwrap()
                .iter()
                .find(|b| b["sessions"][0]["session_id"] == id)
                .unwrap()["suggestion"]
                .clone()
        };
        assert_eq!(
            of("s1"),
            json!({"name": "mercado", "country": "mx", "from": "camera", "minutes": 60})
        );
        assert_eq!(of("s2")["name"], "del bundle");
        assert_eq!(of("s3"), Value::Null);
    }

    #[test]
    fn the_card_adds_its_clips_without_repeating_what_is_saved() {
        let mut f = Fixture::new();
        f.clip("2026-12-19T16:00:00", "taller"); // CLIP/C0001.MP4
        let unit = |id: &str, name: &str, time: &str, project: &str| json!({"id": id, "path": format!("PRIVATE/M4ROOT/CLIP/{name}"), "created_at": time, "camera": "sony", "kind": "video", "project": project});
        let found = f.read(
            json!([]),
            json!({"card": [
                unit("u1", "c0001.mp4", "2026-12-19T16:00:00", ""),
                unit("u2", "C0002.MP4", "2026-12-19T16:10:00", ""),
                unit("u3", "C0003.MP4", "2026-12-19T16:12:00", ""),
                unit("u4", "C0004.MP4", "2026-12-19T16:14:00", "mercado"),
                unit("u5", "C0005.MP4", "", ""),
            ]}),
        );
        assert_eq!(found["card"], json!({"no_time": 1, "already": 1}));
        let blocks = found["outings"][0]["blocks"].as_array().unwrap();
        assert_eq!(blocks.len(), 3);
        assert_eq!(blocks[1]["units"], json!(["u2", "u3"]));
        assert_eq!(
            (&blocks[1]["waiting"], &blocks[1]["suggestion"]["name"]),
            (&json!(true), &json!("mercado"))
        );
        assert_eq!(
            (&blocks[2]["waiting"], &blocks[2]["project"]),
            (&json!(false), &json!("mercado"))
        );
        // A list that is not one, or a clip without its id, is an error and not an empty card.
        let catalog = Catalog::open(f.dir.path()).unwrap();
        for bad in [
            json!({"card": "x"}),
            json!({"card": [{"created_at": "2026-12-19T16:00:00"}]}),
        ] {
            assert_eq!(
                of(&catalog, &json!([]), f.dir.path(), &bad, later())
                    .unwrap_err()
                    .code,
                "invalid_params"
            );
        }
    }

    #[test]
    fn a_note_joins_the_outing_near_it_and_never_makes_one() {
        let mut f = Fixture::new();
        f.clip("2026-12-19T16:00:00", "taller");
        let near = f.note("2026-12-19T17:30:00");
        f.note("2026-12-19T21:00:00");
        let found = f.read(json!([]), json!({}));
        assert_eq!(found["outings"].as_array().unwrap().len(), 1);
        let outing = &found["outings"][0];
        // The outing lasts what was recorded, not until the note.
        assert_eq!(outing["end"], at("2026-12-19T16:00:00"));
        let note = &outing["blocks"][1];
        assert_eq!(note["notes"], json!([{"app": "nuun", "id": near}]));
        assert_eq!(
            (&note["title"], &note["suggestion"]["name"]),
            (&json!("una nota"), &json!("taller"))
        );
        // Reviewed without a project: it no longer asks for one, though it can take it.
        let items = f.dir.path().join("items");
        crate::items::annotate(
            &items,
            &json!({"target": {"app": "nuun", "id": near}, "set": {"review": "kept"}}),
        )
        .unwrap();
        assert_eq!(f.read(json!([]), json!({}))["outings"][0]["waiting"], 0);
        crate::items::annotate(
            &items,
            &json!({"target": {"app": "nuun", "id": near}, "set": {"review": "discarded"}}),
        )
        .unwrap();
        assert_eq!(
            f.read(json!([]), json!({}))["outings"][0]["blocks"]
                .as_array()
                .unwrap()
                .len(),
            1
        );
    }

    #[test]
    fn a_photo_is_looked_at_before_a_video_and_a_raw() {
        let files = |names: &[&str]| {
            json!(
                names
                    .iter()
                    .map(|n| json!({"local_path": n}))
                    .collect::<Vec<_>>()
            )
        };
        assert_eq!(
            preview_file(&files(&["/a/x.DNG", "/a/x.JPG"])).unwrap(),
            "/a/x.JPG"
        );
        assert_eq!(
            preview_file(&files(&["/a/THMBNL/x.JPG", "/a/x.MP4"])).unwrap(),
            "/a/x.MP4"
        );
        assert!(preview_file(&files(&["/a/x.wav"])).is_none());
    }
}
