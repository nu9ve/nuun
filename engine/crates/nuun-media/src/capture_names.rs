//! How a capture of devyat is told apart on disk. The app was called Stalker until 2026-12-28 and the sessions it saved
//! keep that name for good, in its library and in the archive, so both names are read everywhere.

use serde_json::Value;

/// The producer's names, newest first.
pub(crate) const PRODUCERS: [&str; 2] = ["devyat", "stalker"];

/// The session's name without its bundle suffix; `None` when the name is not a session's folder.
pub(crate) fn bundle_title(name: &str) -> Option<&str> {
    let (title, suffix) = name.rsplit_once('.')?;
    PRODUCERS
        .iter()
        .any(|producer| suffix.eq_ignore_ascii_case(producer))
        .then_some(title)
}

/// Whether a name or a path ends in a session's folder.
pub(crate) fn is_bundle(name: &str) -> bool {
    bundle_title(name).is_some()
}

/// `producer` of a session's manifest.
pub(crate) fn is_producer(value: &Value) -> bool {
    value.as_str().is_some_and(|name| PRODUCERS.contains(&name))
}

/// Whether `value` is `<producer>-<contract>`, such as `library/1`.
pub(crate) fn is_schema(value: &Value, contract: &str) -> bool {
    value
        .as_str()
        .and_then(|schema| schema.split_once('-'))
        .is_some_and(|(name, rest)| PRODUCERS.contains(&name) && rest == contract)
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    #[test]
    fn both_names_of_the_app_are_read() {
        for name in PRODUCERS {
            assert_eq!(bundle_title(&format!("a[].{name}")), Some("a[]"));
            assert!(is_bundle(&format!("/x/A.{}", name.to_uppercase())));
            assert!(is_producer(&json!(name)));
            assert!(is_schema(&json!(format!("{name}-library/1")), "library/1"));
        }
        assert!(!is_bundle("/x.stalker/screen.mov") && !is_bundle("devyat") && !is_bundle("a.mov"));
        assert!(!is_producer(&json!("obs")) && !is_producer(&Value::Null));
        assert!(!is_schema(&json!("obs-library/1"), "library/1"));
        assert!(!is_schema(&json!("stalker-library/2"), "library/1"));
    }
}
