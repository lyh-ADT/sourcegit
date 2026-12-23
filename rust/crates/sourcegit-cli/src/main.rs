use std::collections::{BTreeMap, HashSet};
use std::error::Error;
use std::fs;
use std::io::{self, Read, Write};

use sourcegit_core::diff::{DiffLineKind, DiffResult, TextDiff};
use sourcegit_core::status::{Change, ChangeState, ConflictReason};
use sourcegit_core::{
    build_partial_file, parse_commit_numstats, parse_diff, parse_status_v2, parse_text_diff,
    CommitLineStats,
};

fn main() {
    if let Err(error) = run() {
        eprintln!("{error}");
        std::process::exit(1);
    }
}

fn run() -> Result<(), Box<dyn Error>> {
    let args: Vec<String> = std::env::args().skip(1).collect();
    match args.first().map(String::as_str) {
        Some("parse-status") => {
            let input = read_stdin()?;
            let changes = parse_status_v2(&input);
            print(&status_to_json(&changes))?;
        }
        Some("parse-diff") => {
            let input = read_stdin()?;
            let result = parse_diff(&input);
            print(&diff_to_json(&result))?;
        }
        Some("parse-numstat") => {
            let input = read_stdin()?;
            let text = String::from_utf8_lossy(&input);
            let stats = parse_commit_numstats(&text);
            print(&numstat_to_json(&stats))?;
        }
        Some("partial") => {
            let target = build_partial_from_args(&args[1..])?;
            io::stdout().write_all(&target)?;
        }
        Some("--help" | "-h") | None => print_help(),
        Some(other) => return Err(format!("unknown command: {other}").into()),
    }
    Ok(())
}

fn print_help() {
    println!(
        "usage: sourcegit-cli <command> [options]\n\n         commands:\n           parse-status        read \"git status --porcelain=v2 -z\" from stdin, emit JSON\n           parse-diff          read unified diff text from stdin, emit JSON\n           parse-numstat       read \"git show --numstat --format=@@%%H\" from stdin, emit JSON\n           partial --old FILE --diff FILE [--exclude-additions N,N] [--exclude-deletions N,N]\n           --help\n"
    );
}

fn read_stdin() -> io::Result<Vec<u8>> {
    let mut input = Vec::new();
    io::stdin().read_to_end(&mut input)?;
    Ok(input)
}

fn print(text: &str) -> io::Result<()> {
    let mut stdout = io::stdout().lock();
    stdout.write_all(text.as_bytes())?;
    stdout.write_all(b"\n")?;
    stdout.flush()
}

fn build_partial_from_args(args: &[String]) -> Result<Vec<u8>, Box<dyn Error>> {
    let mut old_file: Option<String> = None;
    let mut diff_file: Option<String> = None;
    let mut excluded_additions: HashSet<u32> = HashSet::new();
    let mut excluded_deletions: HashSet<u32> = HashSet::new();

    let mut index = 0;
    while index < args.len() {
        let flag = args[index].as_str();
        let value = args
            .get(index + 1)
            .ok_or_else(|| format!("missing value for {flag}"))?;
        match flag {
            "--old" => old_file = Some(value.clone()),
            "--diff" => diff_file = Some(value.clone()),
            "--exclude-additions" => excluded_additions = parse_number_set(value)?,
            "--exclude-deletions" => excluded_deletions = parse_number_set(value)?,
            _ => return Err(format!("unknown partial option: {flag}").into()),
        }
        index += 2;
    }

    let old_file = old_file.ok_or("--old is required")?;
    let diff_file = diff_file.ok_or("--diff is required")?;
    let old_content = fs::read(old_file)?;
    let diff_content = fs::read(diff_file)?;
    let diff = parse_text_diff(&diff_content);
    Ok(build_partial_file(
        &old_content,
        &diff,
        &excluded_additions,
        &excluded_deletions,
    ))
}

fn parse_number_set(value: &str) -> Result<HashSet<u32>, Box<dyn Error>> {
    let mut set = HashSet::new();
    for part in value.split(',').filter(|part| !part.is_empty()) {
        set.insert(part.parse::<u32>()?);
    }
    Ok(set)
}

fn json_escape(value: &str) -> String {
    let mut out = String::with_capacity(value.len() + 8);
    for ch in value.chars() {
        match ch {
            '"' => out.push_str("\\\""),
            '\\' => out.push_str("\\\\"),
            '\n' => out.push_str("\\n"),
            '\r' => out.push_str("\\r"),
            '\t' => out.push_str("\\t"),
            '\u{08}' => out.push_str("\\b"),
            '\u{0c}' => out.push_str("\\f"),
            ch if (ch as u32) < 0x20 => {
                use std::fmt::Write as _;
                let _ = write!(out, "\\u{:04x}", ch as u32);
            }
            _ => out.push(ch),
        }
    }
    out
}

fn json_string(value: &str) -> String {
    format!("\"{}\"", json_escape(value))
}

fn hex(bytes: &[u8]) -> String {
    let mut out = String::with_capacity(bytes.len() * 2);
    for byte in bytes {
        use std::fmt::Write as _;
        let _ = write!(out, "{byte:02x}");
    }
    out
}

fn status_to_json(changes: &[Change]) -> String {
    let mut out = String::from("{\"changes\":[");
    for (index, change) in changes.iter().enumerate() {
        if index > 0 {
            out.push(',');
        }
        out.push_str("{\"index\":");
        out.push_str(&json_string(state_name(change.index)));
        out.push_str(",\"work_tree\":");
        out.push_str(&json_string(state_name(change.work_tree)));
        out.push_str(",\"conflict_reason\":");
        out.push_str(&json_string(conflict_name(change.conflict_reason)));
        out.push_str(",\"path\":");
        out.push_str(&json_string(&change.path));
        out.push_str(",\"original_path\":");
        out.push_str(&json_string(&change.original_path));
        out.push('}');
    }
    out.push_str("]}");
    out
}

fn diff_to_json(result: &DiffResult) -> String {
    let mut out = String::from("{\"old_hash\":");
    out.push_str(&json_nullable_string(result.old_hash.as_deref()));
    out.push_str(",\"new_hash\":");
    out.push_str(&json_nullable_string(result.new_hash.as_deref()));
    out.push_str(",\"old_mode\":");
    out.push_str(&json_nullable_u32(result.old_mode));
    out.push_str(",\"new_mode\":");
    out.push_str(&json_nullable_u32(result.new_mode));
    out.push_str(&format!(
        ",\"is_binary\":{},\"is_submodule_change\":{}",
        result.is_binary, result.is_submodule_change
    ));
    out.push_str(",\"lfs_diff\":");
    if let Some(lfs) = &result.lfs_diff {
        out.push_str(&format!(
            "{{\"old\":{{\"oid\":{},\"size\":{}}},\"new\":{{\"oid\":{},\"size\":{}}}}}",
            json_string(&lfs.old.oid),
            lfs.old.size,
            json_string(&lfs.new.oid),
            lfs.new.size
        ));
    } else {
        out.push_str("null");
    }
    out.push_str(",\"text_diff\":");
    if let Some(text_diff) = &result.text_diff {
        out.push_str(&text_diff_to_json(text_diff));
    } else {
        out.push_str("null");
    }
    out.push('}');
    out
}

fn text_diff_to_json(diff: &TextDiff) -> String {
    let mut out = String::from("{\"lines\":[");
    for (index, line) in diff.lines.iter().enumerate() {
        if index > 0 {
            out.push(',');
        }
        out.push_str("{\"kind\":");
        out.push_str(&json_string(line_kind_name(line.kind)));
        out.push_str(",\"content\":");
        out.push_str(&json_string(&line.content));
        out.push_str(",\"raw_content_hex\":");
        out.push_str(&json_string(&hex(&line.raw_content)));
        out.push_str(&format!(
            ",\"old_line_number\":{},\"new_line_number\":{},\"no_newline_at_eof\":{}",
            line.old_line_number, line.new_line_number, line.no_newline_at_eof
        ));
        out.push_str(",\"highlights\":[");
        for (highlight_index, highlight) in line.highlights.iter().enumerate() {
            if highlight_index > 0 {
                out.push(',');
            }
            out.push_str(&format!(
                "{{\"start\":{},\"end\":{}}}",
                highlight.start, highlight.end
            ));
        }
        out.push(']');
        out.push('}');
    }
    out.push_str(&format!(
        "],\"max_line_number\":{},\"added_lines\":{},\"deleted_lines\":{}",
        diff.max_line_number, diff.added_lines, diff.deleted_lines
    ));
    out.push_str(",\"old_mode\":");
    out.push_str(&json_nullable_u32(diff.old_mode));
    out.push_str(",\"new_mode\":");
    out.push_str(&json_nullable_u32(diff.new_mode));
    out.push_str(",\"old_hash\":");
    out.push_str(&json_nullable_string(diff.old_hash.as_deref()));
    out.push_str(",\"new_hash\":");
    out.push_str(&json_nullable_string(diff.new_hash.as_deref()));
    out.push('}');
    out
}

fn numstat_to_json(stats: &std::collections::HashMap<String, CommitLineStats>) -> String {
    let sorted: BTreeMap<&String, &CommitLineStats> = stats.iter().collect();
    let mut out = String::from("{\"commits\":[");
    for (index, (sha, stat)) in sorted.iter().enumerate() {
        if index > 0 {
            out.push(',');
        }
        out.push_str("{\"sha\":");
        out.push_str(&json_string(sha));
        out.push_str(&format!(
            ",\"added_lines\":{},\"deleted_lines\":{}",
            stat.added_lines, stat.deleted_lines
        ));
        out.push('}');
    }
    out.push_str("]}");
    out
}

fn json_nullable_string(value: Option<&str>) -> String {
    value.map(json_string).unwrap_or_else(|| "null".to_string())
}

fn json_nullable_u32(value: Option<u32>) -> String {
    value
        .map(|value| value.to_string())
        .unwrap_or_else(|| "null".to_string())
}

fn state_name(state: ChangeState) -> &'static str {
    match state {
        ChangeState::None => "None",
        ChangeState::Modified => "Modified",
        ChangeState::TypeChanged => "TypeChanged",
        ChangeState::Added => "Added",
        ChangeState::Deleted => "Deleted",
        ChangeState::Renamed => "Renamed",
        ChangeState::Copied => "Copied",
        ChangeState::Untracked => "Untracked",
        ChangeState::Conflicted => "Conflicted",
    }
}

fn conflict_name(reason: ConflictReason) -> &'static str {
    match reason {
        ConflictReason::None => "None",
        ConflictReason::BothDeleted => "BothDeleted",
        ConflictReason::AddedByUs => "AddedByUs",
        ConflictReason::DeletedByThem => "DeletedByThem",
        ConflictReason::AddedByThem => "AddedByThem",
        ConflictReason::DeletedByUs => "DeletedByUs",
        ConflictReason::BothAdded => "BothAdded",
        ConflictReason::BothModified => "BothModified",
    }
}

fn line_kind_name(kind: DiffLineKind) -> &'static str {
    match kind {
        DiffLineKind::None => "None",
        DiffLineKind::Normal => "Normal",
        DiffLineKind::Indicator => "Indicator",
        DiffLineKind::Added => "Added",
        DiffLineKind::Deleted => "Deleted",
    }
}
