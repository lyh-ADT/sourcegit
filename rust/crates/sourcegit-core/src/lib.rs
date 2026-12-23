//! Pure, UI-independent helpers extracted from SourceGit.
//!
//! The first milestone intentionally keeps the Git process layer outside this crate so it can be
//! adopted incrementally from the existing Avalonia application.

pub mod diff;
pub mod inline;
pub mod numstat;
pub mod partial;
pub mod status;

pub use diff::{
    parse_diff, parse_text_diff, DiffLine, DiffLineKind, DiffResult, LfsDiff, LfsObject, TextDiff,
    TextRange,
};
pub use inline::{compare_inline, InlineChange};
pub use numstat::{parse_commit_numstats, parse_commit_numstats_for, CommitLineStats};
pub use partial::build_partial_file;
pub use status::{parse_status_v2, Change, ChangeState, ConflictReason};
