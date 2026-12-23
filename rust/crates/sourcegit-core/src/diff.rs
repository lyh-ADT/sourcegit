use crate::inline::compare_inline;

const MAX_INLINE_CONTENT_LENGTH: usize = 1024;
const MAX_INLINE_CHUNKS_PER_LINE: usize = 16;

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum DiffLineKind {
    #[default]
    None,
    Normal,
    Indicator,
    Added,
    Deleted,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub struct TextRange {
    pub start: u32,
    pub end: u32,
}

#[derive(Debug, Clone, PartialEq, Eq, Default)]
pub struct DiffLine {
    pub kind: DiffLineKind,
    pub content: String,
    pub raw_content: Vec<u8>,
    pub old_line_number: u32,
    pub new_line_number: u32,
    pub highlights: Vec<TextRange>,
    pub no_newline_at_eof: bool,
}

#[derive(Debug, Clone, PartialEq, Eq, Default)]
pub struct TextDiff {
    pub lines: Vec<DiffLine>,
    pub max_line_number: u32,
    pub added_lines: usize,
    pub deleted_lines: usize,
    pub old_mode: Option<u32>,
    pub new_mode: Option<u32>,
    pub old_hash: Option<String>,
    pub new_hash: Option<String>,
}

#[derive(Debug, Clone, PartialEq, Eq, Default)]
pub struct LfsObject {
    pub oid: String,
    pub size: i64,
}

#[derive(Debug, Clone, PartialEq, Eq, Default)]
pub struct LfsDiff {
    pub old: LfsObject,
    pub new: LfsObject,
}

#[derive(Debug, Clone, PartialEq, Eq, Default)]
pub struct DiffResult {
    pub old_hash: Option<String>,
    pub new_hash: Option<String>,
    pub old_mode: Option<u32>,
    pub new_mode: Option<u32>,
    pub is_binary: bool,
    pub is_submodule_change: bool,
    pub lfs_diff: Option<LfsDiff>,
    pub text_diff: Option<TextDiff>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
enum LastSink {
    #[default]
    None,
    Result,
    Deleted,
    Added,
}

fn split_lines(input: &[u8]) -> Vec<&[u8]> {
    let mut lines = Vec::new();
    let mut start = 0;
    for (index, &byte) in input.iter().enumerate() {
        if byte == b'\n' {
            lines.push(&input[start..index]);
            start = index + 1;
        }
    }
    if start < input.len() {
        lines.push(&input[start..]);
    }
    lines
}

fn parse_hunk_header(line: &str) -> Option<(u32, u32)> {
    let rest = line.strip_prefix("@@ -")?;
    let (old_part, rest) = rest.split_once(' ')?;
    let rest = rest.strip_prefix('+')?;
    let (new_part, _) = rest.split_once(" @@")?;
    let old_start = old_part.split(',').next()?.parse().ok()?;
    let new_start = new_part.split(',').next()?.parse().ok()?;
    Some((old_start, new_start))
}

fn valid_hash(value: &str) -> bool {
    (6..=64).contains(&value.len())
        && value
            .bytes()
            .all(|byte| byte.is_ascii_hexdigit() && !byte.is_ascii_uppercase())
}

fn parse_mode(value: &str) -> Option<u32> {
    // The C# parser uses int.Parse (decimal), not octal, for these fields.
    value.trim().parse().ok()
}

#[derive(Default)]
struct Parser {
    old_hash: Option<String>,
    new_hash: Option<String>,
    old_mode: Option<u32>,
    new_mode: Option<u32>,
    is_binary: bool,
    is_lfs: bool,
    lfs_diff: Option<LfsDiff>,
    text_diff: TextDiff,
    old_line: u32,
    new_line: u32,
    in_hunk: bool,
    pending_deleted: Vec<DiffLine>,
    pending_added: Vec<DiffLine>,
    last_sink: LastSink,
    stop: bool,
}

impl Parser {
    fn parse_line(&mut self, raw: &[u8]) {
        if raw.is_empty() {
            return;
        }

        let text = String::from_utf8_lossy(raw);
        if self.in_hunk {
            if self.parse_chunk_body_line(raw, &text) {
                return;
            }

            self.flush_pending();
            self.in_hunk = false;
        }

        if let Some((old_start, new_start)) = parse_hunk_header(&text) {
            self.old_line = old_start;
            self.new_line = new_start;
            self.in_hunk = true;
            self.text_diff.lines.push(DiffLine {
                kind: DiffLineKind::Indicator,
                content: text.into_owned(),
                ..DiffLine::default()
            });
            self.last_sink = LastSink::Result;
            return;
        }

        self.parse_header_line(&text);
        if self.is_binary {
            self.stop = true;
        }
    }

    fn parse_header_line(&mut self, text: &str) {
        if text.starts_with("diff ") {
            return;
        }

        if let Some(value) = text.strip_prefix("old mode ") {
            self.old_mode = parse_mode(value);
            return;
        }
        if let Some(value) = text.strip_prefix("new mode ") {
            self.new_mode = parse_mode(value);
            return;
        }
        if let Some(value) = text.strip_prefix("deleted file mode ") {
            self.old_mode = parse_mode(value);
            return;
        }
        if let Some(value) = text.strip_prefix("new file mode ") {
            self.new_mode = parse_mode(value);
            return;
        }

        if let Some(rest) = text.strip_prefix("index ") {
            if let Some(hashes) = rest.split_whitespace().next() {
                if let Some((old, new)) = hashes.split_once("..") {
                    if self.old_hash.is_none() && valid_hash(old) {
                        self.old_hash = Some(old.to_string());
                    }
                    if valid_hash(new) {
                        self.new_hash = Some(new.to_string());
                    }
                }
            }
            return;
        }

        if text.starts_with("Binary files ") {
            self.is_binary = true;
        }
    }

    fn parse_chunk_body_line(&mut self, raw: &[u8], text: &str) -> bool {
        let Some(&prefix) = raw.first() else {
            return false;
        };
        let content = &text[1..];
        let raw_content = raw[1..].to_vec();

        if self.parse_lfs_change(prefix, content) {
            return true;
        }

        match prefix {
            b' ' => {
                self.flush_pending();
                let line = DiffLine {
                    kind: DiffLineKind::Normal,
                    content: content.to_string(),
                    raw_content,
                    old_line_number: self.old_line,
                    new_line_number: self.new_line,
                    ..DiffLine::default()
                };
                self.text_diff.lines.push(line);
                self.old_line += 1;
                self.new_line += 1;
                self.last_sink = LastSink::Result;
                true
            }
            b'+' => {
                let line = DiffLine {
                    kind: DiffLineKind::Added,
                    content: content.to_string(),
                    raw_content,
                    new_line_number: self.new_line,
                    ..DiffLine::default()
                };
                self.pending_added.push(line);
                self.new_line += 1;
                self.text_diff.added_lines += 1;
                self.last_sink = LastSink::Added;
                true
            }
            b'-' => {
                let line = DiffLine {
                    kind: DiffLineKind::Deleted,
                    content: content.to_string(),
                    raw_content,
                    old_line_number: self.old_line,
                    ..DiffLine::default()
                };
                self.pending_deleted.push(line);
                self.old_line += 1;
                self.text_diff.deleted_lines += 1;
                self.last_sink = LastSink::Deleted;
                true
            }
            b'\\' => {
                if content == " No newline at end of file" {
                    self.mark_no_newline_at_eof();
                }
                true
            }
            _ => false,
        }
    }

    fn parse_lfs_change(&mut self, prefix: u8, content: &str) -> bool {
        if self.is_lfs {
            if let Some(lfs) = self.lfs_diff.as_mut() {
                if prefix == b'-' {
                    if let Some(value) = content.strip_prefix("oid sha256:") {
                        lfs.old.oid = value.trim().to_string();
                    } else if let Some(value) = content.strip_prefix("size ") {
                        if let Ok(size) = value.trim().parse::<i64>() {
                            lfs.old.size = size;
                        }
                    }
                } else if prefix == b'+' {
                    if let Some(value) = content.strip_prefix("oid sha256:") {
                        lfs.new.oid = value.trim().to_string();
                    } else if let Some(value) = content.strip_prefix("size ") {
                        if let Ok(size) = value.trim().parse::<i64>() {
                            lfs.new.size = size;
                        }
                    }
                } else if prefix == b' ' {
                    if let Some(value) = content.strip_prefix("size ") {
                        if let Ok(size) = value.trim().parse::<i64>() {
                            lfs.old.size = size;
                            lfs.new.size = size;
                        }
                    }
                }
            }
            return true;
        }

        let first_line = (self.old_line == 1 && self.new_line == 1 && prefix == b' ')
            || (self.old_line == 1 && self.new_line == 0 && prefix == b'-')
            || (self.old_line == 0 && self.new_line == 1 && prefix == b'+');
        if first_line && content.starts_with("version https://git-lfs.github.com/spec/") {
            self.is_lfs = true;
            self.lfs_diff = Some(LfsDiff::default());
            return true;
        }

        false
    }

    fn mark_no_newline_at_eof(&mut self) {
        match self.last_sink {
            LastSink::Added => {
                if let Some(line) = self.pending_added.last_mut() {
                    line.no_newline_at_eof = true;
                } else if let Some(line) = self.text_diff.lines.last_mut() {
                    line.no_newline_at_eof = true;
                }
            }
            LastSink::Deleted => {
                if let Some(line) = self.pending_deleted.last_mut() {
                    line.no_newline_at_eof = true;
                } else if let Some(line) = self.text_diff.lines.last_mut() {
                    line.no_newline_at_eof = true;
                }
            }
            LastSink::Result => {
                if let Some(line) = self.text_diff.lines.last_mut() {
                    line.no_newline_at_eof = true;
                }
            }
            LastSink::None => {}
        }
    }

    fn flush_pending(&mut self) {
        if !self.pending_deleted.is_empty() {
            if self.pending_added.len() == self.pending_deleted.len() {
                let (deleted, added) = (&mut self.pending_deleted, &mut self.pending_added);
                for index in (0..added.len()).rev() {
                    let left = &mut deleted[index];
                    let right = &mut added[index];
                    if left.content.encode_utf16().count() > MAX_INLINE_CONTENT_LENGTH
                        || right.content.encode_utf16().count() > MAX_INLINE_CONTENT_LENGTH
                    {
                        continue;
                    }

                    let chunks = compare_inline(&left.content, &right.content);
                    if chunks.len() > MAX_INLINE_CHUNKS_PER_LINE {
                        continue;
                    }

                    for chunk in chunks {
                        if chunk.deleted_count > 0 {
                            let start = chunk.deleted_start as u32;
                            let end = (chunk.deleted_start + chunk.deleted_count - 1) as u32;
                            left.highlights.push(TextRange { start, end });
                        }
                        if chunk.added_count > 0 {
                            let start = chunk.added_start as u32;
                            let end = (chunk.added_start + chunk.added_count - 1) as u32;
                            right.highlights.push(TextRange { start, end });
                        }
                    }
                }
            }

            self.text_diff.lines.append(&mut self.pending_deleted);
        }

        if !self.pending_added.is_empty() {
            self.text_diff.lines.append(&mut self.pending_added);
        }
    }

    fn finish(mut self) -> DiffResult {
        let mut result = DiffResult {
            old_hash: self.old_hash.clone(),
            new_hash: self.new_hash.clone(),
            old_mode: self.old_mode,
            new_mode: self.new_mode,
            is_binary: self.is_binary,
            is_submodule_change: false,
            lfs_diff: self.lfs_diff.clone(),
            text_diff: None,
        };

        if self.is_lfs || self.is_binary || self.text_diff.lines.is_empty() {
            return result;
        }

        if self.in_hunk {
            self.flush_pending();
            self.in_hunk = false;
        }

        if self.text_diff.lines.len() < 4 {
            let mut is_submodule_change = true;
            for line in self.text_diff.lines.iter().skip(1) {
                if !line.content.starts_with("Subproject commit ") {
                    is_submodule_change = false;
                    break;
                }
            }

            if is_submodule_change {
                result.is_submodule_change = true;
                return result;
            }
        }

        self.text_diff.max_line_number = self.old_line.max(self.new_line);
        self.text_diff.old_mode = self.old_mode;
        self.text_diff.new_mode = self.new_mode;
        self.text_diff.old_hash = self.old_hash;
        self.text_diff.new_hash = self.new_hash;
        result.text_diff = Some(self.text_diff);
        result
    }
}

/// Parses a single-file `git diff --patch` output, including C#-compatible inline highlights,
/// LFS pointer diffs and submodule pointer diffs.
pub fn parse_diff(input: &[u8]) -> DiffResult {
    let mut parser = Parser::default();
    for raw_line in split_lines(input) {
        parser.parse_line(raw_line);
        if parser.stop {
            break;
        }
    }
    parser.finish()
}

/// Convenience wrapper for callers that only need text diffs.
pub fn parse_text_diff(input: &[u8]) -> TextDiff {
    parse_diff(input).text_diff.unwrap_or_default()
}

#[cfg(test)]
mod tests {
    use super::*;

    const TWO_HUNKS: &[u8] = b"diff --git a/a.txt b/a.txt\nindex f384549..28edfb3 100644\n--- a/a.txt\n+++ b/a.txt\n@@ -2 +2 @@ one\n-two\n+TWO\n@@ -4 +4 @@ three\n-four\n+FOUR\n";

    #[test]
    fn parses_hunks_hashes_and_line_numbers() {
        let result = parse_diff(TWO_HUNKS);
        let diff = result.text_diff.as_ref().unwrap();
        assert_eq!(diff.old_hash.as_deref(), Some("f384549"));
        assert_eq!(diff.new_hash.as_deref(), Some("28edfb3"));
        assert_eq!(diff.added_lines, 2);
        assert_eq!(diff.deleted_lines, 2);
        let indicators: Vec<_> = diff
            .lines
            .iter()
            .filter(|line| line.kind == DiffLineKind::Indicator)
            .collect();
        assert_eq!(indicators.len(), 2);
        let deleted: Vec<_> = diff
            .lines
            .iter()
            .filter(|line| line.kind == DiffLineKind::Deleted)
            .collect();
        assert_eq!(deleted[0].old_line_number, 2);
        assert_eq!(deleted[0].content, "two");
        let added: Vec<_> = diff
            .lines
            .iter()
            .filter(|line| line.kind == DiffLineKind::Added)
            .collect();
        assert_eq!(added[0].new_line_number, 2);
        assert_eq!(added[1].new_line_number, 4);
    }

    #[test]
    fn computes_inline_highlights_and_groups_lines() {
        let input = b"@@ -1 +1 @@\n-abc def\n+abc deg\n";
        let diff = parse_text_diff(input);
        assert_eq!(diff.lines.len(), 3);
        assert_eq!(diff.lines[1].kind, DiffLineKind::Deleted);
        assert_eq!(diff.lines[2].kind, DiffLineKind::Added);
        assert_eq!(
            diff.lines[1].highlights,
            vec![TextRange { start: 4, end: 6 }]
        );
        assert_eq!(
            diff.lines[2].highlights,
            vec![TextRange { start: 4, end: 6 }]
        );
    }

    #[test]
    fn preserves_crlf_in_raw_content() {
        let input = b"@@ -2 +2 @@ one\n-two\r\n+TWO\r\n";
        let diff = parse_text_diff(input);
        let added = diff
            .lines
            .iter()
            .find(|line| line.kind == DiffLineKind::Added)
            .unwrap();
        assert_eq!(added.raw_content, b"TWO\r");
        assert_eq!(added.content, "TWO\r");
    }

    #[test]
    fn marks_no_newline_at_eof() {
        let input = b"@@ -2,0 +3 @@ two\n+three\n\\ No newline at end of file\n";
        let diff = parse_text_diff(input);
        let added = diff
            .lines
            .iter()
            .find(|line| line.kind == DiffLineKind::Added)
            .unwrap();
        assert!(added.no_newline_at_eof);
    }

    #[test]
    fn reports_binary_diffs_without_text_diff() {
        let input = b"diff --git a/image.png b/image.png\nBinary files a/image.png and b/image.png differ\n";
        let result = parse_diff(input);
        assert!(result.is_binary);
        assert!(result.text_diff.is_none());
    }

    #[test]
    fn detects_lfs_pointer_diffs() {
        let input = b"diff --git a/lfs.bin b/lfs.bin\nindex aaa..bbb 100644\n--- a/lfs.bin\n+++ b/lfs.bin\n@@ -1,3 +1,3 @@\n version https://git-lfs.github.com/spec/v1\n-oid sha256:aaaaaaaa\n-size 12\n+oid sha256:bbbbbbbb\n+size 34\n";
        let result = parse_diff(input);
        assert!(result.text_diff.is_none());
        let lfs = result.lfs_diff.as_ref().unwrap();
        assert_eq!(lfs.old.oid, "aaaaaaaa");
        assert_eq!(lfs.old.size, 12);
        assert_eq!(lfs.new.oid, "bbbbbbbb");
        assert_eq!(lfs.new.size, 34);
    }

    #[test]
    fn detects_submodule_diffs() {
        let input = b"diff --git a/sub b/sub\nindex aaa..bbb 160000\n--- a/sub\n+++ b/sub\n@@ -1 +1 @@\n-Subproject commit 1111111111111111111111111111111111111111\n+Subproject commit 2222222222222222222222222222222222222222\n";
        let result = parse_diff(input);
        assert!(result.is_submodule_change);
        assert!(result.text_diff.is_none());
    }
}
