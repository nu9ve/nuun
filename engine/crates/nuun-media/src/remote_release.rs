//! devyat de otra Mac (docs/features/stalker-other-mac.md §4.5, E3), on the Mac that recorded (the M4): what the
//! other Mac's signed receipt lets this one free.
//!
//! The suite's rule (inner-core, «mover entre máquinas» §5): the owner of an original may free it with a peer's
//! receipt. Every condition is checked here, and any that fails keeps the original and says why:
//!
//! - The receipt comes from the local agent's `app_read`, which only gives records signed by a machine that is
//!   paired now, and its `origin` names this device and an offer this Mac published ([`remember`]).
//! - It covers exactly the files of that offer, with one SHA-256 per file verified on **every** required volume.
//! - The files have the size and date they were offered with, and every one is read again and gives that SHA-256.
//! - This Mac's own gates: no unfinished operation holds the session, and Clipper here does not use it.
//! - Files go one by one with a journal (`remote-release:<device>:<job>`), the manifest last, so a run that stops in
//!   the middle goes on where it was, and only while the receipt can still be read.
//!
//! «Copiar» frees nothing: the session is only marked as backed up there (`remote-backup:<session>`) and stops being
//! pending. A Mac set to keep its originals (`retain-stalker-source`) treats «Mover» the same way. Where the session
//! is comes from this Mac's own offer, never from the receipt.

use crate::catalog::{Catalog, WritableCatalog, writer_lock, writer_lock_waiting};
use crate::link::{self, APP, Agent};
use crate::remote_capture::exchange_file;
use crate::rules::relative;
use crate::tree::{Root, stamp_json};
use crate::volumes::{Backend, truthy};
use nu9ve_json::{Error, Result, digest, require};
use nu9ve_volumes::{EntryKind, fs, stamp};
use serde_json::{Map, Value, json};
use std::collections::{BTreeMap, BTreeSet};
use std::path::{Path, PathBuf};

/// Every offer this Mac published and may still get a receipt for, by its id: the agent forgets an offer when it is
/// withdrawn or expires, and the receipt can come later.
const OFFERS: &str = "link-offers";
/// How long an offer whose session is no longer in its place is remembered (its library may be on another disk).
const FORGET_AFTER: i64 = 30 * 86_400;
const JOURNAL: &str = "nuun-remote-release/1";

/// Clipper's answer about some paths; while it lives, Clipper's exclusion is held.
type Inspect<'a> = Box<dyn Fn(&[(String, Option<String>)]) -> Result<Value> + 'a>;

fn text<'a>(value: &'a Value, key: &str) -> &'a str {
    value[key].as_str().unwrap_or_default()
}

fn list<'a>(value: &'a Value, key: &str) -> impl Iterator<Item = &'a Value> {
    value[key].as_array().into_iter().flatten()
}

// ---- what this Mac offered ------------------------------------------------------------------------------------

/// Keeps this Mac's live offers in the catalog and returns every one it remembers.
pub(crate) fn remember(home: &Path, agent: &dyn Agent) -> Result<Map<String, Value>> {
    let saved = Catalog::open(home)?
        .get(OFFERS)?
        .and_then(|v| v.as_object().cloned())
        .unwrap_or_default();
    let now = crate::remote_capture::now_secs();
    let live = agent.call("link_offers", json!({"app": APP}))?;
    let mut known = saved.clone();
    for offer in list(&live, "offers").filter(|o| o["app"] == APP) {
        let id = text(offer, "offer_id");
        let Ok(bundle) = crate::remote_capture::offer_bundle(offer) else {
            continue;
        };
        if !nu9ve_link::valid_offer_id(id) || known.contains_key(id) {
            continue;
        }
        known.insert(
            id.to_owned(),
            json!({"root": offer["root"], "bundle": bundle, "files": offer["files"], "remembered_at": now}),
        );
    }
    known.retain(|_, offer| {
        bundle_path(offer).is_dir()
            || now - offer["remembered_at"].as_i64().unwrap_or_default() < FORGET_AFTER
    });
    if known != saved {
        let _lock = writer_lock_waiting(home)?;
        WritableCatalog::open(home)?.set(OFFERS, &Value::Object(known.clone()))?;
    }
    Ok(known)
}

fn bundle_path(offer: &Value) -> PathBuf {
    Path::new(text(offer, "root")).join(text(offer, "bundle"))
}

// ---- the other Mac's receipt ----------------------------------------------------------------------------------

/// One receipt that names an offer of this Mac, as the agent gave it.
struct Receipt<'a> {
    device: &'a str,
    name: String,
    body: &'a Value,
}

impl Receipt<'_> {
    fn job(&self) -> &str {
        text(self.body, "job_id")
    }

    fn journal_key(&self) -> String {
        format!("remote-release:{}:{}", self.device, self.job())
    }

    /// Bytes and SHA-256 per file, once the receipt proves every required destination holds exactly what `offer`
    /// listed.
    fn covered(&self, offer: &Value) -> Result<BTreeMap<String, (u64, String)>> {
        let invalid = |message: &str| Error::new("receipt_invalid", message);
        let partial = |message: String| Error::new("receipt_incomplete", message);
        let origin = &self.body["origin"];
        require(
            origin["bundle"] == offer["bundle"]
                && matches!(text(origin, "mode"), "move" | "copy")
                && crate::captures::python_uuid(text(origin, "session_id")).is_some(),
            "receipt_invalid",
            "El recibo no corresponde a la sesión que esta Mac ofreció",
        )?;
        if !matches!(text(self.body, "state"), "source_retained" | "completed") {
            return Err(partial("La copia en la otra Mac no terminó".into()));
        }
        let required: BTreeSet<&str> = list(self.body, "required_volumes")
            .filter_map(Value::as_str)
            .filter(|id| !id.is_empty())
            .collect();
        if required.is_empty() || list(self.body, "required_volumes").count() != required.len() {
            return Err(invalid("El recibo no dice en qué discos quedó la copia"));
        }
        let mut covered = BTreeMap::new();
        for file in list(self.body, "files") {
            let path = text(file, "path");
            let sha = text(file, "sha256");
            let bytes = file["bytes"].as_u64();
            relative(path)?;
            let (Some(bytes), true) = (bytes, nu9ve_link::valid_sha256(sha)) else {
                return Err(partial(format!("El recibo no trae el SHA-256 de {path}")));
            };
            for volume in &required {
                let verified = list(file, "verified").any(|v| {
                    v["volume_id"] == *volume
                        && v["sha256"] == sha
                        && !text(v, "verified_at").is_empty()
                });
                if !verified {
                    return Err(partial(format!(
                        "{path} no está verificado en todos los discos de la otra Mac"
                    )));
                }
            }
            if covered
                .insert(path.to_owned(), (bytes, sha.to_owned()))
                .is_some()
            {
                return Err(invalid("El recibo repite un archivo"));
            }
        }
        let offered: BTreeMap<&str, Option<u64>> = list(offer, "files")
            .map(|f| (text(f, "path"), f["bytes"].as_u64()))
            .collect();
        let same = offered.len() == covered.len()
            && covered
                .iter()
                .all(|(path, (bytes, _))| offered.get(path.as_str()) == Some(&Some(*bytes)));
        if !same {
            return Err(partial(
                "El recibo no cubre todos los archivos de la sesión que esta Mac ofreció".into(),
            ));
        }
        let manifest = covered.get(&format!("{}/manifest.json", text(offer, "bundle")));
        require(
            manifest.is_some_and(|(_, sha)| origin["manifest_sha256"] == *sha),
            "receipt_invalid",
            "El manifiesto del recibo no es el de la sesión",
        )?;
        Ok(covered)
    }
}

// ---- release --------------------------------------------------------------------------------------------------

/// The `remote_receipts_apply` method: free here what a paired Mac moved and verified, and mark what it copied.
pub fn apply(home: &Path, backend: &dyn Backend, params: &Value) -> Result<Value> {
    if let Some(unexpected) = params
        .as_object()
        .and_then(|p| p.keys().find(|k| k.as_str() != "progress_id"))
    {
        return Err(Error::new(
            "invalid_params",
            format!("Unexpected parameter: {unexpected}"),
        ));
    }
    let acquire = || -> Result<Inspect<'static>> {
        let guard = crate::clipper_release::Guard::acquire(home)?;
        Ok(Box::new(move |paths| guard.inspect(paths)))
    };
    let device = || {
        let found = crate::suite_device::current(link::is_isolated(), &json!({"peek": true}))?;
        found["device"]["device_id"]
            .as_str()
            .map(str::to_owned)
            .ok_or_else(|| {
                Error::new(
                    "device_unavailable",
                    "Esta Mac no tiene identidad en la suite todavía",
                )
            })
    };
    link::agent(|agent| {
        Pass {
            home,
            backend,
            agent,
            progress_id: params["progress_id"].as_str(),
            acquire: &acquire,
            hook: &|_, _| Ok(()),
        }
        .run(&device)
    })
}

/// One pass over the receipts of the paired Macs.
struct Pass<'a> {
    home: &'a Path,
    backend: &'a dyn Backend,
    agent: &'a dyn Agent,
    progress_id: Option<&'a str>,
    acquire: &'a dyn Fn() -> Result<Inspect<'static>>,
    hook: crate::transfer::Hook<'a>,
}

enum Outcome {
    /// Nothing left to do for this receipt.
    Settled,
    Released(u64),
    BackedUp,
}

impl Pass<'_> {
    fn run(&self, device: &dyn Fn() -> Result<String>) -> Result<Value> {
        let offers = remember(self.home, self.agent)?;
        let (mut released, mut backed_up) = (Vec::new(), Vec::new());
        let mut retained: BTreeMap<PathBuf, Value> = BTreeMap::new();
        let mut settled: BTreeSet<PathBuf> = BTreeSet::new();
        // Nothing of what was offered is still here and nothing was left halfway: the other Macs are not asked.
        if !offers.values().any(|o| bundle_path(o).is_dir()) && !self.unfinished()? {
            return Ok(json!({"released": released, "backed_up": backed_up, "retained": []}));
        }
        let me = device()?;
        // Best effort: without the other Mac, what it published before is still read and still signed.
        let _ = self.agent.call("link_sync", json!({}));
        let rows = self.agent.call("app_read", json!({"app": APP}))?;
        let mut clipper: Option<Result<Inspect<'static>>> = None;
        for row in list(&rows, "files") {
            let body = &row["body_untrusted"];
            let origin = &body["origin"];
            if body["schema"] != "nuun-link-receipt/1"
                || text(body, "job_id").is_empty()
                || row["file"] != exchange_file(text(body, "job_id"))
                || origin["kind"] != "remote_capture"
                || origin["device_id"] != me
            {
                continue;
            }
            let Some(offer) = offers.get(text(origin, "offer_id")) else {
                continue;
            };
            let receipt = Receipt {
                device: text(row, "device_id"),
                name: crate::remote_capture::shown_name(&row["device_name_untrusted"]),
                body,
            };
            let path = bundle_path(offer);
            let name = text(offer, "bundle");
            let mut item = json!({"path": path, "session_id": origin["session_id"],
                "name": name.rfind('.').map_or(name, |dot| &name[..dot]),
                "device_id": receipt.device, "device_name_untrusted": receipt.name});
            match self.settle(&receipt, offer, &mut clipper) {
                Ok(Outcome::Settled) => {}
                Ok(Outcome::Released(bytes)) => {
                    item["bytes"] = json!(bytes);
                    released.push(item);
                    settled.insert(path);
                }
                Ok(Outcome::BackedUp) => {
                    backed_up.push(item);
                    settled.insert(path);
                }
                Err(error) => {
                    item["code"] = json!(error.code);
                    item["reason"] = json!(error.message);
                    retained.insert(path, item);
                }
            }
        }
        // Another receipt of the same session may have settled it.
        retained.retain(|path, _| !settled.contains(path));
        let retained: Vec<Value> = retained.into_values().collect();
        Ok(json!({"released": released, "backed_up": backed_up, "retained": retained}))
    }

    fn unfinished(&self) -> Result<bool> {
        Ok(Catalog::open(self.home)?
            .json_rows(
                "SELECT value FROM metadata WHERE key LIKE 'remote-release:%'",
                [],
            )?
            .iter()
            .any(|journal| journal["state"] == "applying"))
    }

    fn settle(
        &self,
        receipt: &Receipt,
        offer: &Value,
        clipper: &mut Option<Result<Inspect<'static>>>,
    ) -> Result<Outcome> {
        let catalog = Catalog::open(self.home)?;
        let journal = catalog.get(&receipt.journal_key())?;
        if journal.as_ref().is_some_and(|j| j["state"] == "completed") {
            return Ok(Outcome::Settled);
        }
        if journal.is_none() && !bundle_path(offer).is_dir() {
            return Ok(Outcome::Settled);
        }
        let covered = receipt.covered(offer)?;
        let keep = receipt.body["origin"]["mode"] == "copy"
            || catalog
                .get("retain-stalker-source")?
                .is_some_and(|v| truthy(&v));
        if journal.is_none() {
            if keep && self.marked(&catalog, receipt)? {
                return Ok(Outcome::Settled);
            }
            unchanged(offer)?;
            if keep {
                return self.mark_backed_up(receipt, offer);
            }
        }
        let inspect = clipper
            .get_or_insert_with(|| (self.acquire)())
            .as_ref()
            .map_err(Clone::clone)?;
        self.free(receipt, offer, &covered, inspect)
    }

    /// Whether this same receipt already marked its session: what happens to the folder afterwards is not its news.
    fn marked(&self, catalog: &Catalog, receipt: &Receipt) -> Result<bool> {
        let (key, mark) = backup_mark(receipt, "");
        Ok(catalog.get(&key)?.is_some_and(|known| {
            known["job_id"] == mark["job_id"] && known["device_id"] == mark["device_id"]
        }))
    }

    fn mark_backed_up(&self, receipt: &Receipt, offer: &Value) -> Result<Outcome> {
        let origin = &receipt.body["origin"];
        let (_, sha) = session_of(offer, origin)?;
        let (key, mark) = backup_mark(receipt, &sha);
        let _lock = writer_lock_waiting(self.home)?;
        WritableCatalog::open(self.home)?.set(&key, &mark)?;
        Ok(Outcome::BackedUp)
    }

    fn free(
        &self,
        receipt: &Receipt,
        offer: &Value,
        covered: &BTreeMap<String, (u64, String)>,
        inspect: &Inspect<'static>,
    ) -> Result<Outcome> {
        let _lock = writer_lock(self.home)?;
        let catalog = WritableCatalog::open(self.home)?;
        let key = receipt.journal_key();
        let bundle = bundle_path(offer);
        crate::captures::not_in_use(&Catalog::open(self.home)?, &bundle)?;
        let paths = [(bundle.display().to_string(), None)];
        clear(&inspect(&paths)?)?;
        let origin = Root::open(Path::new(text(offer, "root")))?;
        let total: u64 = covered.values().map(|(bytes, _)| bytes).sum();
        let mut progress = crate::action::ActionProgress::new(
            &catalog,
            self.progress_id,
            crate::action::Action::new("release"),
            "hashing_source",
        )?;
        progress.meter.total = total;
        progress.meter.files_total = covered.len();
        progress.report()?;
        let mut plan = match catalog.get(&key)? {
            Some(journal) => {
                let same = list(&journal, "entries").count() == covered.len()
                    && list(&journal, "entries").all(|e| {
                        covered.get(text(e, "path")).is_some_and(|(bytes, sha)| {
                            e["sha256"] == *sha && e["stamp"]["size"] == *bytes
                        })
                    });
                require(
                    journal["schema"] == JOURNAL
                        && journal["source_root"] == offer["root"]
                        && journal["scope"] == offer["bundle"]
                        && journal["cleaned"].is_object()
                        && same,
                    "receipt_invalid",
                    "El recibo ya no es el que empezó a liberar esta sesión",
                )?;
                journal
            }
            None => self.review(receipt, offer, covered, &origin, &mut progress)?,
        };
        crate::release::check_source(self.backend, &plan)?;
        crate::release::validate_remaining(&origin, &plan)?;
        catalog.set(&key, &plan)?;
        progress.stage = "releasing_originals";
        progress.report()?;
        let entries: Vec<Value> = list(&plan, "entries").cloned().collect();
        for entry in &entries {
            let path = text(entry, "path");
            if plan["cleaned"][path] == "done" {
                continue;
            }
            (self.hook)("before_unlink", entry)?;
            crate::release::check_source(self.backend, &plan)?;
            clear(&inspect(&paths)?)?;
            if let Some(found) = origin.stat(path)?.map(|s| stamp_json(&s)) {
                // Read whole and compared with the receipt in `review`; the same stamp is the same file.
                require(
                    entry["stamp"] == found,
                    "source_changed",
                    format!("{path} cambió: se conserva el original"),
                )?;
                plan["cleaned"][path] = json!("intent");
                catalog.set(&key, &plan)?;
                origin.unlink(path, Some(&found))?;
                (self.hook)("after_unlink", entry)?;
            } else {
                require(
                    plan["cleaned"][path] == "intent",
                    "source_changed",
                    format!("{path} ya no está y nüün no lo quitó"),
                )?;
            }
            plan["cleaned"][path] = json!("done");
            catalog.set(&key, &plan)?;
        }
        crate::release::validate_remaining(&origin, &plan)?;
        prune(&bundle);
        (self.hook)("before_complete", &Value::Null)?;
        plan["state"] = json!("completed");
        plan["completed_at"] = json!(nu9ve_time::now_utc());
        let (mark_key, mark) = backup_mark(receipt, text(&plan, "manifest_sha256"));
        let tx = rusqlite::Transaction::new_unchecked(
            catalog.db(),
            rusqlite::TransactionBehavior::Immediate,
        )
        .map_err(crate::catalog::sql)?;
        catalog.set(&key, &plan)?;
        catalog.set(&mark_key, &mark)?;
        catalog.event(
            receipt.job(),
            "remote_release_completed",
            &json!({"bytes": total, "scope": plan["scope"], "device_id": receipt.device}),
        )?;
        tx.commit().map_err(crate::catalog::sql)?;
        progress.stage = "release_complete";
        progress.report()?;
        Ok(Outcome::Released(total))
    }

    /// Reads every file again and compares it with the receipt; what comes out is the journal, nothing freed yet.
    fn review(
        &self,
        receipt: &Receipt,
        offer: &Value,
        covered: &BTreeMap<String, (u64, String)>,
        origin: &Root,
        progress: &mut crate::action::ActionProgress,
    ) -> Result<Value> {
        let bundle = text(offer, "bundle");
        let source_identity = self.backend.describe(&origin.path, false)?;
        let (session, manifest_sha256) = session_of(offer, &receipt.body["origin"])?;
        let (found, protected) = crate::release::selected_files(origin, bundle, true)?;
        require(
            protected.is_empty(),
            "source_changed",
            "La sesión tiene dentro trabajo de otra app: se conserva el original",
        )?;
        require(
            found.len() == covered.len() && found.iter().all(|path| covered.contains_key(path)),
            "source_changed",
            "La sesión tiene archivos que la otra Mac no copió: se conserva el original",
        )?;
        // The manifest goes last: until then the folder still says which session it is.
        let manifest = format!("{bundle}/manifest.json");
        let mut order: Vec<&String> = covered.keys().filter(|path| **path != manifest).collect();
        order.extend(covered.keys().filter(|path| **path == manifest));
        let mut entries = Vec::new();
        let mut done = 0;
        for path in order {
            let (bytes, sha) = &covered[path];
            progress.meter.holding(path, "", "", "verify");
            progress.report()?;
            let read = crate::release::checked_hash(origin, path)?;
            let Some((_, stamp)) = read.filter(|(read, _)| read == sha) else {
                return Err(Error::new(
                    "source_changed",
                    format!("{path} no es lo que copió la otra Mac: se conserva el original"),
                ));
            };
            entries.push(json!({"path": path, "stamp": stamp, "sha256": sha}));
            done += bytes;
            progress.meter.reach(done);
        }
        // The dates again, after reading everything.
        unchanged(offer)?;
        Ok(json!({
            "schema": JOURNAL, "id": receipt.job(), "created_at": nu9ve_time::now_utc(), "state": "applying",
            "device_id": receipt.device, "device_name": receipt.name, "receipt_digest": digest(receipt.body),
            "offer_id": receipt.body["origin"]["offer_id"], "session_id": session,
            "manifest_sha256": manifest_sha256, "source_root": offer["root"], "source_identity": source_identity,
            "scope": bundle, "entries": entries, "preserved": [], "cleaned": {},
        }))
    }
}

/// Every file has the size and the date it was offered with.
fn unchanged(offer: &Value) -> Result<()> {
    let root = Path::new(text(offer, "root"));
    for file in list(offer, "files") {
        nu9ve_link::check_offered(root, file).map_err(|_| {
            Error::new(
                "source_changed",
                format!(
                    "{} cambió desde que la otra Mac lo copió: se conserva el original",
                    text(file, "path")
                ),
            )
        })?;
    }
    Ok(())
}

/// The session (a lowercase UUID) and the manifest's SHA-256 of the offered folder, which are the receipt's.
fn session_of(offer: &Value, origin: &Value) -> Result<(String, String)> {
    let (manifest, sha) = crate::stalker_manifest::manifest_at(&bundle_path(offer))?;
    let session = crate::stalker_manifest::uuid(&manifest["sessionID"])?;
    require(
        crate::captures::python_uuid(text(origin, "session_id")).as_ref() == Some(&session)
            && origin["manifest_sha256"] == sha,
        "source_changed",
        "El manifiesto cambió desde que la otra Mac copió la sesión: se conserva el original",
    )?;
    Ok((session, sha))
}

fn backup_mark(receipt: &Receipt, manifest_sha256: &str) -> (String, Value) {
    let origin = &receipt.body["origin"];
    let session = crate::captures::python_uuid(text(origin, "session_id")).unwrap_or_default();
    (
        format!("remote-backup:{session}"),
        json!({"session_id": session, "manifest_sha256": manifest_sha256, "mode": origin["mode"],
            "device_id": receipt.device, "device_name": receipt.name, "job_id": receipt.job(),
            "backed_up_at": nu9ve_time::now_utc()}),
    )
}

fn clear(consumers: &Value) -> Result<()> {
    let blockers: Vec<&str> = list(consumers, "blockers")
        .filter_map(Value::as_str)
        .collect();
    require(
        consumers["blockers"].is_array() && blockers.is_empty() && !truthy(&consumers["relinks"]),
        "dependencies_blocked",
        if blockers.is_empty() {
            "Clipper de esta Mac usa la sesión".to_owned()
        } else {
            blockers.join("; ")
        },
    )
}

/// Removes what a freed bundle leaves: Finder's files and empty folders, never following a link. Anything else stays
/// with its folder.
fn prune(folder: &Path) {
    if !stamp(folder).is_ok_and(|s| s.kind == EntryKind::Dir) {
        return;
    }
    for entry in std::fs::read_dir(folder).into_iter().flatten().flatten() {
        let path = entry.path();
        match stamp(&path).map(|s| s.kind) {
            Ok(EntryKind::Dir) => prune(&path),
            Ok(EntryKind::File)
                if crate::scan::finder_noise(&entry.file_name().to_string_lossy()) =>
            {
                let _ = std::fs::remove_file(&path);
            }
            _ => {}
        }
    }
    if std::fs::remove_dir(folder).is_ok()
        && let Some(parent) = folder.parent()
    {
        let _ = fs::sync_dir(parent);
    }
}

#[cfg(test)]
mod tests {
    //! Two Macs in temporary folders with fixture disks: the M4 offers its session, the M1 copies it for real and
    //! publishes its receipt, and the M4 reads that receipt. Each failure starts from that same good receipt.

    use super::*;
    use crate::remote_capture::fake::Channel;
    use crate::remote_capture::tests::{SESSION, apply as copy, m4, offer, plan_remote};
    use crate::volumes::test_backend::{Setup, setup};
    use std::cell::{Cell, RefCell};
    use std::rc::Rc;

    struct Macs {
        m4: Setup,
        bundle: PathBuf,
        channel: Rc<Channel>,
    }

    /// What Clipper on the M4 answers, and how often it was asked.
    #[derive(Default)]
    struct Clipper {
        blockers: Rc<RefCell<Vec<String>>>,
        busy: Cell<bool>,
        asked: Cell<usize>,
    }

    impl Macs {
        /// A session of the M4 already copied and verified by the M1, its receipt published.
        fn copied(mode: &str) -> Self {
            let (m4, bundle) = m4(200_000);
            let channel = Rc::new(Channel::new());
            offer(&m4, &channel);
            remember(&m4.home, channel.as_ref()).unwrap();
            let m1 = setup();
            let plan = plan_remote(&m1, &channel, json!({"mode": mode})).unwrap();
            let job = copy(&m1, &channel, &plan).unwrap();
            assert_eq!(job["exchange_receipt"]["state"], "published", "{job}");
            Self {
                m4,
                bundle,
                channel,
            }
        }

        fn pass(&self, clipper: &Clipper, hook: crate::transfer::Hook) -> Result<Value> {
            self.pass_as("m4-device", clipper, hook)
        }

        fn pass_as(
            &self,
            me: &str,
            clipper: &Clipper,
            hook: crate::transfer::Hook,
        ) -> Result<Value> {
            let acquire = || -> Result<Inspect<'static>> {
                clipper.asked.set(clipper.asked.get() + 1);
                require(
                    !clipper.busy.get(),
                    "clipper_busy",
                    "Clipper tiene trabajo activo",
                )?;
                let blockers = clipper.blockers.clone();
                Ok(Box::new(move |_| {
                    Ok(json!({"blockers": *blockers.borrow(), "relinks": []}))
                }))
            };
            Pass {
                home: &self.m4.home,
                backend: &self.m4.backend,
                agent: self.channel.as_ref(),
                progress_id: None,
                acquire: &acquire,
                hook,
            }
            .run(&|| Ok(me.to_owned()))
        }

        fn run(&self) -> Value {
            self.pass(&Clipper::default(), &|_, _| Ok(())).unwrap()
        }

        /// The receipt as the M1 published it, changed by `edit`.
        fn receipt(&self, edit: impl FnOnce(&mut Value)) {
            edit(&mut self.channel.published.borrow_mut()[0]["body"]);
        }

        fn files(&self) -> Vec<String> {
            let mut names: Vec<String> = std::fs::read_dir(&self.bundle)
                .into_iter()
                .flatten()
                .flatten()
                .map(|e| e.file_name().to_string_lossy().into_owned())
                .collect();
            names.sort();
            names
        }

        fn whole(&self) -> bool {
            self.files() == [".DS_Store", "events.json", "manifest.json", "screen.mov"]
        }

        /// Nothing freed, and why.
        fn kept(&self, code: &str) {
            let answer = self.run();
            assert!(self.whole(), "{:?} {answer}", self.files());
            assert_eq!(answer["released"], json!([]), "{answer}");
            assert_eq!(answer["retained"][0]["code"], code, "{answer}");
            assert!(!text(&answer["retained"][0], "reason").is_empty());
        }

        fn captures(&self) -> Value {
            crate::captures::captures_method(
                &Catalog::open(&self.m4.home).unwrap(),
                &json!({"root": self.m4.card}),
            )
            .unwrap()
        }
    }

    #[test]
    fn a_moved_and_verified_session_is_freed_once_and_its_offer_goes() {
        let macs = Macs::copied("move");
        let size = std::fs::metadata(macs.bundle.join("manifest.json"))
            .unwrap()
            .len();
        let answer = macs.run();
        let freed = &answer["released"][0];
        assert_eq!(freed["bytes"], json!(200_000 + 2 + size), "{answer}");
        assert_eq!(
            (&freed["name"], &freed["device_name_untrusted"]),
            (&json!("fixture"), &json!("M1 de prueba"))
        );
        assert_eq!(answer["retained"], json!([]));
        // The folder goes whole, with what Finder left in it, and the library stays.
        assert!(!macs.bundle.exists() && macs.m4.card.is_dir());
        offer(&macs.m4, &macs.channel);
        assert!(macs.channel.offers.borrow().is_empty());
        assert_eq!(macs.run()["released"], json!([]));
        // The receipt was used: the same session put back later is not freed by it again, nor pending.
        std::fs::create_dir(&macs.bundle).unwrap();
        std::fs::write(macs.bundle.join("manifest.json"), b"{}").unwrap();
        assert_eq!(
            macs.run(),
            json!({"released": [], "backed_up": [], "retained": []})
        );
        assert!(macs.bundle.join("manifest.json").exists());
    }

    #[test]
    fn a_receipt_that_does_not_cover_everything_frees_nothing() {
        let macs = Macs::copied("move");
        let good = macs.channel.published.borrow()[0]["body"].clone();
        type Edit = Box<dyn Fn(&mut Value)>;
        let edits: Vec<(&str, Edit)> = vec![
            // Only one of the two required disks verified a file.
            (
                "receipt_incomplete",
                Box::new(|b| {
                    b["files"][2]["verified"].as_array_mut().unwrap().pop();
                }),
            ),
            // The same disk twice is not two disks.
            (
                "receipt_incomplete",
                Box::new(|b| {
                    let first = b["files"][0]["verified"][0].clone();
                    b["files"][0]["verified"][1] = first;
                }),
            ),
            (
                "receipt_incomplete",
                Box::new(|b| {
                    b["files"][0]["verified"][1]["sha256"] = json!("0".repeat(64));
                }),
            ),
            (
                "receipt_incomplete",
                Box::new(|b| b["files"][0]["sha256"] = Value::Null),
            ),
            (
                "receipt_incomplete",
                Box::new(|b| {
                    b["files"].as_array_mut().unwrap().remove(0);
                }),
            ),
            (
                "receipt_incomplete",
                Box::new(|b| b["files"][0]["bytes"] = json!(1)),
            ),
            (
                "receipt_incomplete",
                Box::new(|b| b["state"] = json!("copying")),
            ),
            (
                "receipt_invalid",
                Box::new(|b| b["required_volumes"] = json!([])),
            ),
            (
                "receipt_invalid",
                Box::new(|b| b["origin"]["mode"] = json!("borrar")),
            ),
            (
                "receipt_invalid",
                Box::new(|b| b["origin"]["bundle"] = json!("otra.stalker")),
            ),
            (
                "receipt_invalid",
                Box::new(|b| {
                    b["origin"]["manifest_sha256"] = json!("0".repeat(64));
                }),
            ),
            // Every disk agrees on bytes that are not the original's.
            (
                "source_changed",
                Box::new(|b| {
                    let other = json!("1".repeat(64));
                    b["files"][2]["sha256"] = other.clone();
                    for v in b["files"][2]["verified"].as_array_mut().unwrap() {
                        v["sha256"] = other.clone();
                    }
                }),
            ),
        ];
        assert_eq!(
            text(&good["files"][2], "path"),
            "fixture.stalker/screen.mov"
        );
        for (code, edit) in edits {
            macs.receipt(|body| {
                *body = good.clone();
                edit(body);
            });
            macs.kept(code);
        }
        macs.receipt(|body| *body = good);
        assert_eq!(macs.run()["released"].as_array().unwrap().len(), 1);
    }

    #[test]
    fn a_receipt_that_is_not_for_this_mac_or_not_from_a_paired_one_is_not_read() {
        let macs = Macs::copied("move");
        let nothing = json!({"released": [], "backed_up": [], "retained": []});
        let clipper = Clipper::default();
        let other = macs.pass_as("another-mac", &clipper, &|_, _| Ok(()));
        assert_eq!(other.unwrap(), nothing);
        macs.channel.paired.set(false);
        assert_eq!(macs.run(), nothing);
        macs.channel.paired.set(true);
        // An offer this Mac never made.
        let good = macs.channel.published.borrow()[0]["body"].clone();
        macs.receipt(|b| b["origin"]["offer_id"] = json!("f".repeat(32)));
        assert_eq!(macs.run(), nothing);
        // A receipt under another job's name.
        macs.receipt(|b| {
            *b = good.clone();
            b["job_id"] = json!("otro");
        });
        assert_eq!(macs.run(), nothing);
        assert!(macs.whole());
        assert_eq!(clipper.asked.get(), 0);
        // The M1 away: what it had published is enough, it is signed.
        macs.receipt(|b| *b = good);
        macs.channel.online.set(false);
        assert_eq!(macs.run()["released"].as_array().unwrap().len(), 1);
    }

    #[test]
    fn an_original_that_changed_since_the_copy_is_kept() {
        let macs = Macs::copied("move");
        let screen = macs.bundle.join("screen.mov");
        let before = std::fs::read(&screen).unwrap();
        let date = std::fs::metadata(&screen).unwrap().modified().unwrap();
        // The same size and the same date, other bytes: only reading it again tells.
        let mut other = before.clone();
        other[1234] ^= 1;
        std::fs::write(&screen, &other).unwrap();
        let dated = |to| {
            std::fs::File::options()
                .write(true)
                .open(&screen)
                .unwrap()
                .set_modified(to)
                .unwrap()
        };
        dated(date);
        macs.kept("source_changed");
        // The right bytes with another date: it was touched after the offer.
        std::fs::write(&screen, &before).unwrap();
        dated(date + std::time::Duration::from_secs(5));
        macs.kept("source_changed");
        dated(date);
        // Something the other Mac never saw.
        std::fs::write(macs.bundle.join("notas.txt"), b"mias").unwrap();
        let answer = macs.run();
        assert_eq!(answer["retained"][0]["code"], "source_changed", "{answer}");
        assert!(screen.exists());
        std::fs::remove_file(macs.bundle.join("notas.txt")).unwrap();
        assert_eq!(macs.run()["released"].as_array().unwrap().len(), 1);
    }

    #[test]
    fn clipper_or_an_unfinished_operation_of_this_mac_keeps_it() {
        let macs = Macs::copied("move");
        let clipper = Clipper::default();
        clipper.busy.set(true);
        let answer = macs.pass(&clipper, &|_, _| Ok(())).unwrap();
        assert_eq!(answer["retained"][0]["code"], "clipper_busy");
        clipper.busy.set(false);
        clipper
            .blockers
            .borrow_mut()
            .push("Fuente en uso: clase".into());
        let answer = macs.pass(&clipper, &|_, _| Ok(())).unwrap();
        assert_eq!(answer["retained"][0]["code"], "dependencies_blocked");
        assert_eq!(answer["retained"][0]["reason"], "Fuente en uso: clase");
        clipper.blockers.borrow_mut().clear();
        let db = rusqlite::Connection::open(macs.m4.home.join("catalog.sqlite3")).unwrap();
        let plan =
            json!({"source": macs.m4.card, "files": [{"path": "fixture.stalker/screen.mov"}]});
        db.execute(
            "INSERT INTO jobs VALUES('j','d',?,'paused',NULL,'x','x')",
            [plan.to_string()],
        )
        .unwrap();
        macs.kept("capture_in_use");
        db.execute("DELETE FROM jobs", []).unwrap();
        // Clipper starts using it halfway: what is left stays, and the next pass goes on from there.
        let blockers = clipper.blockers.clone();
        let answer = macs
            .pass(&clipper, &move |step, _| {
                if step == "after_unlink" {
                    *blockers.borrow_mut() = vec!["Fuente en uso: clase".into()];
                }
                Ok(())
            })
            .unwrap();
        assert_eq!(answer["retained"][0]["code"], "dependencies_blocked");
        assert_eq!(macs.files(), [".DS_Store", "manifest.json", "screen.mov"]);
        clipper.blockers.borrow_mut().clear();
        let answer = macs.pass(&clipper, &|_, _| Ok(())).unwrap();
        assert_eq!(answer["released"].as_array().unwrap().len(), 1, "{answer}");
        assert!(!macs.bundle.exists());
    }

    #[test]
    fn a_release_cut_at_any_step_goes_on_and_only_with_its_receipt() {
        for (step, nth) in [
            ("before_unlink", 0),
            ("after_unlink", 0),
            ("before_unlink", 2),
            ("after_unlink", 2),
            ("before_complete", 0),
        ] {
            let macs = Macs::copied("move");
            let seen = Cell::new(0);
            let answer = macs
                .pass(&Clipper::default(), &|at, _| {
                    if at == step {
                        seen.set(seen.get() + 1);
                        require(seen.get() != nth + 1, "fixture_interrupted", "stopped")?;
                    }
                    Ok(())
                })
                .unwrap();
            assert_eq!(
                answer["retained"][0]["code"], "fixture_interrupted",
                "{step} {nth}"
            );
            // Without the receipt it does not go on.
            macs.channel.paired.set(false);
            let left = macs.files();
            assert_eq!(macs.run()["released"], json!([]));
            assert_eq!(macs.files(), left);
            macs.channel.paired.set(true);
            // Nor with another one under the same name.
            let good = macs.channel.published.borrow()[0]["body"].clone();
            macs.receipt(|b| {
                let other = json!("1".repeat(64));
                b["files"][2]["sha256"] = other.clone();
                for v in b["files"][2]["verified"].as_array_mut().unwrap() {
                    v["sha256"] = other.clone();
                }
            });
            let answer = macs.run();
            assert_eq!(answer["retained"][0]["code"], "receipt_invalid", "{answer}");
            assert_eq!(macs.files(), left);
            macs.receipt(|b| *b = good);
            let answer = macs.run();
            assert_eq!(
                answer["released"].as_array().unwrap().len(),
                1,
                "{step} {nth}: {answer}"
            );
            assert!(!macs.bundle.exists());
        }
    }

    #[test]
    fn a_file_put_back_during_a_cut_release_is_not_removed() {
        let macs = Macs::copied("move");
        let _ = macs.pass(&Clipper::default(), &|at, _| {
            require(at != "after_unlink", "fixture_interrupted", "stopped")
        });
        assert_eq!(macs.files(), [".DS_Store", "manifest.json", "screen.mov"]);
        std::fs::write(macs.bundle.join("events.json"), b"[]").unwrap();
        let answer = macs.run();
        assert_eq!(answer["retained"][0]["code"], "source_changed", "{answer}");
        assert!(macs.whole());
    }

    #[test]
    fn a_copy_only_marks_the_session_and_so_does_a_mac_that_keeps_its_originals() {
        for (mode, retain) in [("copy", false), ("move", true)] {
            let macs = Macs::copied(mode);
            if retain {
                WritableCatalog::open(&macs.m4.home)
                    .unwrap()
                    .set("retain-stalker-source", &json!(true))
                    .unwrap();
            }
            assert_eq!(macs.captures()["pending"].as_array().unwrap().len(), 1);
            let clipper = Clipper::default();
            let answer = macs.pass(&clipper, &|_, _| Ok(())).unwrap();
            assert_eq!(answer["backed_up"].as_array().unwrap().len(), 1, "{answer}");
            assert!(macs.whole() && clipper.asked.get() == 0);
            let seen = macs.captures();
            assert_eq!(seen["pending"], json!([]));
            let session = &seen["sessions"][0];
            assert_eq!(session["session_id"], SESSION.to_lowercase());
            assert_eq!(
                (
                    &session["archived"],
                    &session["remote_backup"]["device_name"]
                ),
                (&json!(true), &json!("M1 de prueba"))
            );
            // Not pending: its offer goes. And the same receipt has no more to say.
            offer(&macs.m4, &macs.channel);
            assert!(macs.channel.offers.borrow().is_empty());
            assert_eq!(
                macs.run(),
                json!({"released": [], "backed_up": [], "retained": []})
            );
            // Another manifest is another revision: pending again.
            let path = macs.bundle.join("manifest.json");
            let manifest = std::fs::read_to_string(&path).unwrap();
            std::fs::write(&path, manifest.replace("Clase de prueba", "Otro título")).unwrap();
            let seen = macs.captures();
            assert_eq!(seen["pending"].as_array().unwrap().len(), 1);
            assert!(seen["sessions"][0]["remote_backup"].is_null());
        }
    }

    /// Links are never followed: neither a file nor the folder that became one.
    #[cfg(unix)]
    #[test]
    fn a_link_in_the_session_is_not_followed() {
        let macs = Macs::copied("move");
        let elsewhere = macs.m4.card.with_file_name("afuera");
        std::fs::rename(&macs.bundle, &elsewhere).unwrap();
        std::os::unix::fs::symlink(&elsewhere, &macs.bundle).unwrap();
        let answer = macs.run();
        assert_eq!(answer["released"], json!([]), "{answer}");
        assert!(macs.whole());
        std::fs::remove_file(&macs.bundle).unwrap();
        std::fs::rename(&elsewhere, &macs.bundle).unwrap();
        std::fs::rename(macs.bundle.join("screen.mov"), &elsewhere).unwrap();
        std::os::unix::fs::symlink(&elsewhere, macs.bundle.join("screen.mov")).unwrap();
        let answer = macs.run();
        assert_eq!(answer["released"], json!([]), "{answer}");
        assert!(elsewhere.exists() && macs.whole());
    }

    #[test]
    fn offers_are_remembered_after_the_agent_forgets_them() {
        let (m4, bundle) = m4(10);
        let channel = Channel::new();
        offer(&m4, &channel);
        let known = remember(&m4.home, &channel).unwrap();
        assert_eq!(known.len(), 1);
        channel.offers.borrow_mut().clear();
        assert_eq!(remember(&m4.home, &channel).unwrap(), known);
        // Its session gone for a month, so is the offer.
        std::fs::remove_dir_all(&bundle).unwrap();
        assert_eq!(remember(&m4.home, &channel).unwrap().len(), 1);
        let mut old = known.clone();
        for offer in old.values_mut() {
            offer["remembered_at"] = json!(crate::remote_capture::now_secs() - FORGET_AFTER - 1);
        }
        WritableCatalog::open(&m4.home)
            .unwrap()
            .set(OFFERS, &Value::Object(old))
            .unwrap();
        assert!(remember(&m4.home, &channel).unwrap().is_empty());
    }
}
