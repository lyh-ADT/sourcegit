# Rust core prototype

This workspace contains the first, UI-independent pieces of the planned Rust migration:

- `crates/sourcegit-core`: status porcelain-v2 parser, unified diff parser, partial-file builder, and commit numstat parser.
- `crates/sourcegit-bench`: dependency-free synthetic benchmark for the parsers and partial-file builder.

The Avalonia application does not depend on these crates yet. The prototype is intentionally standalone so behavior can be tested and benchmarked against the existing C# implementation before any FFI or UI integration.

```sh
cd rust
cargo test --workspace
cargo run -p sourcegit-bench --release
```

The Rust tests mirror the existing C# coverage for hunk/line selection, CRLF, missing final newlines, pure insertion/deletion hunks, renames, porcelain-v2 status records, and numstat totals.
