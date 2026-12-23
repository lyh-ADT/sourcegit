# Rust core prototype

This workspace contains the first, UI-independent pieces of the planned Rust migration:

- `crates/sourcegit-core`: status porcelain-v2 parser, full unified diff parser (inline highlights, LFS pointers and submodule pointers), partial-file builder, and commit numstat parser.
- `crates/sourcegit-cli`: stdin/stdout bridge used by the C# differential tests and the sidecar integration.
- `crates/sourcegit-bench`: dependency-free synthetic benchmark for the parsers and partial-file builder.

The Avalonia application does not link these crates yet; it uses the standalone CLI through the sidecar bridge. The prototype stays standalone so behavior can be tested and benchmarked against the existing C# implementation before any FFI or UI integration.

```sh
cd rust
cargo test --workspace
cargo run -p sourcegit-bench --release
```

The Rust tests mirror the existing C# coverage for hunk/line selection, CRLF, missing final newlines, pure insertion/deletion hunks, renames, porcelain-v2 status records, and numstat totals.

The C# test suite includes `RustCoreDifferentialTests`, which runs the CLI on real git output and compares the results with `QueryLocalChanges`, `Commands.Diff`, `PartialChangeBuilder`, and `QueryCommitLineStats`. If the CLI has not been built the tests are skipped locally; CI sets `SOURCEGIT_REQUIRE_RUST_CLI=1` and fails rather than skipping.

## C# sidecar

The Avalonia application uses the Rust sidecar by default when the CLI can be found for:

- status parsing in `QueryLocalChanges`;
- numstat parsing in `QueryCommitLineStats`;
- partial-file generation in `WorkingCopy`'s commit planner;
- full diff parsing in `Commands.Diff` (including inline highlights, LFS and submodule results).

Disable it with:

```sh
export SOURCEGIT_RUST_SIDECAR=0
```

If the CLI is unavailable or returns an error, the C# implementation is used as fallback. `SOURCEGIT_RUST_SIDECAR=1` explicitly enables it as well; `0`, `false`, `off` and `no` disable it. The diff size limit remains in C#: when a diff exceeds 5 MB the sidecar is skipped and the existing too-large path is used. Windows CI publishes `sourcegit-cli.exe` next to `SourceGit.exe`; on other platforms the CLI must be provided separately (or pointed to with `SOURCEGIT_RUST_CLI`).
