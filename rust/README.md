# Rust core prototype

This workspace contains the first, UI-independent pieces of the planned Rust migration:

- `crates/sourcegit-core`: status porcelain-v2 parser, unified diff parser, partial-file builder, and commit numstat parser.
- `crates/sourcegit-cli`: stdin/stdout bridge used by the C# differential tests and future sidecar integration.
- `crates/sourcegit-bench`: dependency-free synthetic benchmark for the parsers and partial-file builder.

The Avalonia application does not depend on these crates yet. The prototype is intentionally standalone so behavior can be tested and benchmarked against the existing C# implementation before any FFI or UI integration.

```sh
cd rust
cargo test --workspace
cargo run -p sourcegit-bench --release
```

The Rust tests mirror the existing C# coverage for hunk/line selection, CRLF, missing final newlines, pure insertion/deletion hunks, renames, porcelain-v2 status records, and numstat totals.

The C# test suite includes `RustCoreDifferentialTests`, which runs the CLI on real git output and compares the results with `QueryLocalChanges`, `Commands.Diff`, `PartialChangeBuilder`, and `QueryCommitLineStats`. If the CLI has not been built the tests are skipped locally; CI sets `SOURCEGIT_REQUIRE_RUST_CLI=1` and fails rather than skipping.

## Opt-in C# sidecar

The Avalonia application has an opt-in bridge for the first three operations:

- status parsing in `QueryLocalChanges`;
- numstat parsing in `QueryCommitLineStats`;
- partial-file generation in `WorkingCopy`'s commit planner.

Enable it with:

```sh
export SOURCEGIT_RUST_SIDECAR=1
export SOURCEGIT_RUST_CLI=/path/to/sourcegit-cli
```

If the CLI is unavailable or returns an error, the C# implementation is used as fallback. The diff parser itself is still C# because the Rust prototype does not yet reproduce inline highlights/LFS/submodule handling; do not replace it until those are ported and differentially tested.
