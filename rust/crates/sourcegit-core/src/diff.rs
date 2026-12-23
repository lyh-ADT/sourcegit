#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum DiffLineKind {
    #[default]
    None,
    Normal,
    Indicator,
    Added,
    Deleted,
}

#[derive(Debug, Clone, PartialEq, Eq, Default)]
pub struct DiffLine {
    pub kind: DiffLineKind,
    pub content: String,
    pub raw_content: Vec<u8>,
    pub old_line_number: u32,
    pub new_line_number: u32,
    pub no_newline_at_eof: bool,
}

#[derive(Debug, Clone, PartialEq, Eq, Default)]
pub struct TextDiff {
    pub lines: Vec<DiffLine>,
    pub old_hash: Option<String>,
    pub new_hash: Option<String>,
    pub old_mode: Option<u32>,
    pub new_mode: Option<u32>,
    pub added_lines: usize,
    pub deleted_lines: usize,
    pub is_binary: bool,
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

fn parse_hex_hash(value: &str) -> Option<String> {
    if value.is_empty() || !value.bytes().all(|b| b.is_ascii_hexdigit()) {
        return None;
    }
    Some(value.to_string())
}

/// Parses the text output of `git diff --patch` (single-file output for the full fidelity used
/// by the partial-commit builder). File headers are consumed as metadata; hunk lines become
/// `DiffLine` values.
pub fn parse_text_diff(input: &[u8]) -> TextDiff {
    let mut result = TextDiff::default();
    let mut old_line = 0u32;
    let mut new_line = 0u32;
    let mut in_hunk = false;

    for raw_line in split_lines(input) {
        if raw_line.starts_with(b"@@ ") {
            let text = String::from_utf8_lossy(raw_line);
            if let Some((old_start, new_start)) = parse_hunk_header(&text) {
                old_line = old_start;
                new_line = new_start;
                in_hunk = true;
                result.lines.push(DiffLine {
                    kind: DiffLineKind::Indicator,
                    content: text.into_owned(),
                    ..DiffLine::default()
                });
            }
            continue;
        }

        if raw_line.starts_with(b"diff --git ") {
            in_hunk = false;
            continue;
        }

        if in_hunk {
            let Some(&prefix) = raw_line.first() else {
                continue;
            };
            let raw_content = raw_line[1..].to_vec();
            let content = String::from_utf8_lossy(&raw_content).into_owned();

            match prefix {
                b' ' => {
                    result.lines.push(DiffLine {
                        kind: DiffLineKind::Normal,
                        content,
                        raw_content,
                        old_line_number: old_line,
                        new_line_number: new_line,
                        ..DiffLine::default()
                    });
                    old_line += 1;
                    new_line += 1;
                }
                b'+' => {
                    result.lines.push(DiffLine {
                        kind: DiffLineKind::Added,
                        content,
                        raw_content,
                        new_line_number: new_line,
                        ..DiffLine::default()
                    });
                    new_line += 1;
                    result.added_lines += 1;
                }
                b'-' => {
                    result.lines.push(DiffLine {
                        kind: DiffLineKind::Deleted,
                        content,
                        raw_content,
                        old_line_number: old_line,
                        ..DiffLine::default()
                    });
                    old_line += 1;
                    result.deleted_lines += 1;
                }
                b'\\' => {
                    if content == " No newline at end of file" {
                        if let Some(last) = result.lines.last_mut() {
                            last.no_newline_at_eof = true;
                        }
                    }
                }
                _ => {
                    // A malformed/unknown line ends the current hunk; subsequent file headers
                    // are handled by the normal header parser.
                    in_hunk = false;
                }
            }
            continue;
        }

        let text = String::from_utf8_lossy(raw_line);
        if let Some(value) = text.strip_prefix("new file mode ") {
            result.new_mode = u32::from_str_radix(value.trim(), 8).ok();
        } else if let Some(value) = text.strip_prefix("deleted file mode ") {
            result.old_mode = u32::from_str_radix(value.trim(), 8).ok();
        } else if let Some(value) = text.strip_prefix("old mode ") {
            result.old_mode = u32::from_str_radix(value.trim(), 8).ok();
        } else if let Some(value) = text.strip_prefix("new mode ") {
            result.new_mode = u32::from_str_radix(value.trim(), 8).ok();
        } else if let Some(rest) = text.strip_prefix("index ") {
            if let Some(hashes) = rest.split_whitespace().next() {
                if let Some((old, new)) = hashes.split_once("..") {
                    if result.old_hash.is_none() {
                        result.old_hash = parse_hex_hash(old);
                    }
                    result.new_hash = parse_hex_hash(new);
                }
            }
        } else if text.starts_with("Binary files ") || text.starts_with("GIT binary patch") {
            result.is_binary = true;
        }
    }

    result
}

#[cfg(test)]
mod tests {
    use super::*;

    const TWO_HUNKS: &[u8] = b"diff --git a/a.txt b/a.txt\nindex f384549..28edfb3 100644\n--- a/a.txt\n+++ b/a.txt\n@@ -2 +2 @@ one\n-two\n+TWO\n@@ -4 +4 @@ three\n-four\n+FOUR\n";

    #[test]
    fn parses_hunks_hashes_and_line_numbers() {
        let diff = parse_text_diff(TWO_HUNKS);
        assert_eq!(diff.old_hash.as_deref(), Some("f384549"));
        assert_eq!(diff.new_hash.as_deref(), Some("28edfb3"));
        assert_eq!(diff.added_lines, 2);
        assert_eq!(diff.deleted_lines, 2);
        let indicators: Vec<_> = diff
            .lines
            .iter()
            .filter(|l| l.kind == DiffLineKind::Indicator)
            .collect();
        assert_eq!(indicators.len(), 2);
        let deleted: Vec<_> = diff
            .lines
            .iter()
            .filter(|l| l.kind == DiffLineKind::Deleted)
            .collect();
        assert_eq!(deleted[0].old_line_number, 2);
        assert_eq!(deleted[0].content, "two");
        let added: Vec<_> = diff
            .lines
            .iter()
            .filter(|l| l.kind == DiffLineKind::Added)
            .collect();
        assert_eq!(added[0].new_line_number, 2);
        assert_eq!(added[1].new_line_number, 4);
    }

    #[test]
    fn preserves_crlf_in_raw_content() {
        let input = b"@@ -2 +2 @@ one\n-two\r\n+TWO\r\n";
        let diff = parse_text_diff(input);
        let added = diff
            .lines
            .iter()
            .find(|l| l.kind == DiffLineKind::Added)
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
            .find(|l| l.kind == DiffLineKind::Added)
            .unwrap();
        assert!(added.no_newline_at_eof);
    }

    #[test]
    fn reports_binary_diffs() {
        let input = b"diff --git a/image.png b/image.png\nBinary files a/image.png and b/image.png differ\n";
        let diff = parse_text_diff(input);
        assert!(diff.is_binary);
        assert!(diff.lines.is_empty());
    }
}
