use std::collections::HashSet;

use crate::diff::{DiffLineKind, TextDiff};

fn parse_old_range(header: &str) -> Option<(u32, u32)> {
    let rest = header.strip_prefix("@@ -")?;
    let old_part = rest.split(' ').next()?;
    let mut fields = old_part.split(',');
    let old_start = fields.next()?.parse().ok()?;
    let old_count = match fields.next() {
        Some(value) => value.parse().ok()?,
        None => 1,
    };
    Some((old_start, old_count))
}

/// Applies only the selected additions/deletions of `diff` to `old_content`.
///
/// The selection sets contain line numbers to exclude from the commit:
/// - `excluded_additions`: new-file line numbers of added lines to omit;
/// - `excluded_deletions`: old-file line numbers of deletions to keep.
///
/// This mirrors the SourceGit C# `PartialChangeBuilder` byte-for-byte, including CRLF and
/// "no newline at end of file" handling.
pub fn build_partial_file(
    old_content: &[u8],
    diff: &TextDiff,
    excluded_additions: &HashSet<u32>,
    excluded_deletions: &HashSet<u32>,
) -> Vec<u8> {
    let old_lines: Vec<&[u8]> = old_content.split_inclusive(|&byte| byte == b'\n').collect();
    let mut output = Vec::with_capacity(old_content.len());
    let mut old_index = 0usize;
    let mut index = 0usize;

    while index < diff.lines.len() {
        let line = &diff.lines[index];
        if line.kind != DiffLineKind::Indicator {
            index += 1;
            continue;
        }

        let Some((old_start, old_count)) = parse_old_range(&line.content) else {
            index += 1;
            continue;
        };
        let copy_until = if old_count == 0 {
            old_start as usize
        } else {
            old_start.saturating_sub(1) as usize
        };
        let copy_until = copy_until.min(old_lines.len());
        while old_index < copy_until {
            output.extend_from_slice(old_lines[old_index]);
            old_index += 1;
        }

        index += 1;
        while index < diff.lines.len() && diff.lines[index].kind != DiffLineKind::Indicator {
            let body = &diff.lines[index];
            match body.kind {
                DiffLineKind::Normal => {
                    if old_index < old_lines.len() {
                        output.extend_from_slice(old_lines[old_index]);
                    }
                    old_index += 1;
                }
                DiffLineKind::Deleted => {
                    // An excluded deletion keeps the old line; otherwise the deletion is part of
                    // the partial commit and the old line is omitted.
                    if excluded_deletions.contains(&body.old_line_number)
                        && old_index < old_lines.len()
                    {
                        output.extend_from_slice(old_lines[old_index]);
                    }
                    old_index += 1;
                }
                DiffLineKind::Added => {
                    if !excluded_additions.contains(&body.new_line_number) {
                        output.extend_from_slice(&body.raw_content);
                        if !body.no_newline_at_eof {
                            output.push(b'\n');
                        }
                    }
                }
                _ => {}
            }
            index += 1;
        }
    }

    while old_index < old_lines.len() {
        output.extend_from_slice(old_lines[old_index]);
        old_index += 1;
    }

    output
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::diff::parse_text_diff;

    fn exclusions(additions: &[u32], deletions: &[u32]) -> (HashSet<u32>, HashSet<u32>) {
        (
            additions.iter().copied().collect(),
            deletions.iter().copied().collect(),
        )
    }

    #[test]
    fn selects_hunks_and_lines() {
        let old = b"one\ntwo\nthree\nfour\n";
        let diff =
            parse_text_diff(b"@@ -2 +2 @@ one\n-two\n+TWO\n@@ -4 +4 @@ three\n-four\n+FOUR\n");

        let (adds, dels) = exclusions(&[4], &[4]);
        assert_eq!(
            build_partial_file(old, &diff, &adds, &dels),
            b"one\nTWO\nthree\nfour\n"
        );

        let (adds, dels) = exclusions(&[2], &[]);
        assert_eq!(
            build_partial_file(old, &diff, &adds, &dels),
            b"one\nthree\nFOUR\n"
        );

        let empty = HashSet::new();
        assert_eq!(
            build_partial_file(old, &diff, &empty, &empty),
            b"one\nTWO\nthree\nFOUR\n"
        );
    }

    #[test]
    fn builds_added_file_from_selected_lines() {
        let diff = parse_text_diff(b"@@ -0,0 +1,3 @@\n+a\n+b\n+c\n");
        let (adds, dels) = exclusions(&[2], &[]);
        assert_eq!(build_partial_file(b"", &diff, &adds, &dels), b"a\nc\n");
    }

    #[test]
    fn preserves_missing_final_newline() {
        let diff = parse_text_diff(b"@@ -2,0 +3 @@ two\n+three\n\\ No newline at end of file\n");
        let empty = HashSet::new();
        assert_eq!(
            build_partial_file(b"one\ntwo\n", &diff, &empty, &empty),
            b"one\ntwo\nthree"
        );
    }

    #[test]
    fn preserves_crlf() {
        let diff = parse_text_diff(b"@@ -2 +2 @@ one\n-two\r\n+TWO\r\n");
        let empty = HashSet::new();
        assert_eq!(
            build_partial_file(b"one\r\ntwo\r\n", &diff, &empty, &empty),
            b"one\r\nTWO\r\n"
        );
    }

    #[test]
    fn handles_pure_insertion_and_deletion_hunks() {
        let old = b"one\ntwo\nthree\n";

        let inserted = parse_text_diff(b"@@ -2,0 +3 @@ two\n+INSERTED\n");
        let empty = HashSet::new();
        assert_eq!(
            build_partial_file(old, &inserted, &empty, &empty),
            b"one\ntwo\nINSERTED\nthree\n"
        );
        let (adds, dels) = exclusions(&[3], &[]);
        assert_eq!(build_partial_file(old, &inserted, &adds, &dels), old);

        let deleted = parse_text_diff(b"@@ -2 +1,0 @@ one\n-two\n");
        assert_eq!(
            build_partial_file(old, &deleted, &empty, &empty),
            b"one\nthree\n"
        );
        let (adds, dels) = exclusions(&[], &[2]);
        assert_eq!(build_partial_file(old, &deleted, &adds, &dels), old);
    }

    #[test]
    fn ignores_diff_headers_around_renames() {
        let diff = parse_text_diff(
            b"diff --git a/old.txt b/new.txt\nsimilarity index 50%\nrename from old.txt\nrename to new.txt\nindex aaa..bbb 100644\n--- a/old.txt\n+++ b/new.txt\n@@ -2 +2 @@ a\n-b\n+B\n@@ -4 +4 @@ c\n-d\n+D\n",
        );
        let (adds, dels) = exclusions(&[4], &[4]);
        assert_eq!(
            build_partial_file(b"a\nb\nc\nd\n", &diff, &adds, &dels),
            b"a\nB\nc\nd\n"
        );
    }
}
