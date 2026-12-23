use std::collections::HashSet;
use std::time::Instant;

use sourcegit_core::{build_partial_file, parse_status_v2, parse_text_diff};

fn main() {
    bench_diff_and_partial_builder();
    bench_status_parser();
}

fn bench_diff_and_partial_builder() {
    const CHANGED_LINES: usize = 20_000;

    let mut diff_text = String::with_capacity(CHANGED_LINES * 32);
    diff_text.push_str("diff --git a/generated.txt b/generated.txt\n");
    diff_text.push_str("@@ -1,20000 +1,20000 @@\n");
    for index in 0..CHANGED_LINES {
        diff_text.push('-');
        diff_text.push_str(&format!("old line {index}\n"));
        diff_text.push('+');
        diff_text.push_str(&format!("new line {index}\n"));
    }

    let mut old_content = String::with_capacity(CHANGED_LINES * 16);
    for index in 0..CHANGED_LINES {
        old_content.push_str(&format!("old line {index}\n"));
    }

    let start = Instant::now();
    let diff = parse_text_diff(diff_text.as_bytes());
    let parse_ms = start.elapsed().as_secs_f64() * 1000.0;

    let start = Instant::now();
    let result = build_partial_file(
        old_content.as_bytes(),
        &diff,
        &HashSet::new(),
        &HashSet::new(),
    );
    let build_ms = start.elapsed().as_secs_f64() * 1000.0;

    println!(
        "diff: {CHANGED_LINES} changed lines, parsed={} lines/{:.3} ms, partial build={:.3} ms, output={} bytes",
        diff.lines.len(),
        parse_ms,
        build_ms,
        result.len()
    );
}

fn bench_status_parser() {
    const FILES: usize = 10_000;
    let mut status_text = String::with_capacity(FILES * 140);
    for index in 0..FILES {
        status_text.push_str(&format!(
            "1 .M N... 100644 100644 100644 aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa path/{index}.txt\0"
        ));
    }

    let start = Instant::now();
    let changes = parse_status_v2(status_text.as_bytes());
    let elapsed_ms = start.elapsed().as_secs_f64() * 1000.0;
    println!(
        "status: {FILES} records, parsed={} changes in {:.3} ms",
        changes.len(),
        elapsed_ms
    );
}
