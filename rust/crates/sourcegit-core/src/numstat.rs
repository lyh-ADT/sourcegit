use std::collections::HashMap;

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub struct CommitLineStats {
    pub added_lines: usize,
    pub deleted_lines: usize,
}

impl CommitLineStats {
    pub fn total_lines(&self) -> usize {
        self.added_lines + self.deleted_lines
    }
}

/// Parses the output of `git show --numstat --format=@@%H`.
///
/// A commit that produces no numstat lines (empty commit, merge with no first-parent changes,
/// or binary-only changes) is left absent; use `parse_commit_numstats_for` when a zero entry is
/// required for every requested revision.
pub fn parse_commit_numstats(output: &str) -> HashMap<String, CommitLineStats> {
    let mut result: HashMap<String, CommitLineStats> = HashMap::new();
    let mut current: Option<String> = None;

    for line in output.lines() {
        if let Some(sha) = line.strip_prefix("@@") {
            let sha = sha.trim();
            if sha.is_empty() {
                current = None;
            } else {
                result.entry(sha.to_string()).or_default();
                current = Some(sha.to_string());
            }
            continue;
        }

        let Some(sha) = current.as_deref() else {
            continue;
        };
        if line.is_empty() {
            continue;
        }

        let mut fields = line.splitn(3, '\t');
        let Some(added) = fields.next() else { continue };
        let Some(deleted) = fields.next() else {
            continue;
        };
        let (Ok(added), Ok(deleted)) = (added.parse::<usize>(), deleted.parse::<usize>()) else {
            // Binary files are reported as "-\t-\tpath" and are deliberately skipped.
            continue;
        };

        if let Some(stats) = result.get_mut(sha) {
            stats.added_lines += added;
            stats.deleted_lines += deleted;
        }
    }

    result
}

/// Parses commit stats and ensures every requested revision has an entry (zero if absent).
pub fn parse_commit_numstats_for(
    output: &str,
    commits: &[String],
) -> HashMap<String, CommitLineStats> {
    let mut result = parse_commit_numstats(output);
    for sha in commits {
        result.entry(sha.clone()).or_default();
    }
    result
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn sums_multiple_files_and_skips_binary_entries() {
        let output = "@@1111111111111111111111111111111111111111\n\n1\t1\ta.txt\n3\t0\tb.txt\n-\t-\timage.png\n\n";
        let stats = parse_commit_numstats(output);
        let one = stats
            .get("1111111111111111111111111111111111111111")
            .unwrap();
        assert_eq!(one.added_lines, 4);
        assert_eq!(one.deleted_lines, 1);
        assert_eq!(one.total_lines(), 5);
    }

    #[test]
    fn fills_zero_entries_for_empty_commits() {
        let commits = vec![
            "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa".to_string(),
            "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb".to_string(),
        ];
        let output = "@@aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\n\n2\t0\ta.txt\n";
        let stats = parse_commit_numstats_for(output, &commits);
        assert_eq!(
            stats["aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"].added_lines,
            2
        );
        assert_eq!(
            stats["bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"].total_lines(),
            0
        );
    }
}
