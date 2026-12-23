#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum ChangeState {
    #[default]
    None,
    Modified,
    TypeChanged,
    Added,
    Deleted,
    Renamed,
    Copied,
    Untracked,
    Conflicted,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum ConflictReason {
    #[default]
    None,
    BothDeleted,
    AddedByUs,
    DeletedByThem,
    AddedByThem,
    DeletedByUs,
    BothAdded,
    BothModified,
}

#[derive(Debug, Clone, PartialEq, Eq, Default)]
pub struct Change {
    pub index: ChangeState,
    pub work_tree: ChangeState,
    pub path: String,
    pub original_path: String,
    pub conflict_reason: ConflictReason,
}

impl ChangeState {
    fn from_status_char(ch: char) -> Self {
        match ch {
            'M' => Self::Modified,
            'T' => Self::TypeChanged,
            'A' => Self::Added,
            'D' => Self::Deleted,
            'R' => Self::Renamed,
            'C' => Self::Copied,
            '?' => Self::Untracked,
            _ => Self::None,
        }
    }
}

/// Parses the NUL-separated output of `git status --porcelain=v2 -z`.
pub fn parse_status_v2(input: &[u8]) -> Vec<Change> {
    let mut changes: Vec<Change> = Vec::new();
    let mut waiting_original_path = false;

    for record in input.split(|&byte| byte == 0) {
        if waiting_original_path {
            if let Some(last) = changes.last_mut() {
                last.original_path = String::from_utf8_lossy(record).into_owned();
            }
            waiting_original_path = false;
            continue;
        }

        if record.is_empty() {
            continue;
        }

        let line = String::from_utf8_lossy(record);
        if let Some(path) = line.strip_prefix("? ") {
            changes.push(Change {
                work_tree: ChangeState::Untracked,
                path: path.to_string(),
                ..Change::default()
            });
            continue;
        }

        let first = line.as_bytes()[0];
        match first {
            // 1 <XY> <sub> <mH> <mI> <mW> <hH> <hI> <path>
            b'1' => {
                let parts: Vec<&str> = line.splitn(9, ' ').collect();
                if parts.len() != 9 || parts[1].len() < 2 {
                    continue;
                }

                let index = ChangeState::from_status_char(parts[1].as_bytes()[0] as char);
                let work_tree = ChangeState::from_status_char(parts[1].as_bytes()[1] as char);
                if index == ChangeState::None && work_tree == ChangeState::None {
                    continue;
                }

                changes.push(Change {
                    index,
                    work_tree,
                    path: parts[8].to_string(),
                    ..Change::default()
                });
            }

            // 2 <XY> <sub> <mH> <mI> <mW> <hH> <hI> <X><score> <path>
            // followed by the original path as the next NUL record.
            b'2' => {
                let parts: Vec<&str> = line.splitn(10, ' ').collect();
                if parts.len() != 10 || parts[1].len() < 2 {
                    continue;
                }

                let index = ChangeState::from_status_char(parts[1].as_bytes()[0] as char);
                let work_tree = ChangeState::from_status_char(parts[1].as_bytes()[1] as char);
                changes.push(Change {
                    index,
                    work_tree,
                    path: parts[9].to_string(),
                    ..Change::default()
                });
                waiting_original_path = true;
            }

            // u <XY> <sub> <m1> <m2> <m3> <mW> <h1> <h2> <h3> <path>
            b'u' => {
                let parts: Vec<&str> = line.splitn(11, ' ').collect();
                if parts.len() != 11 {
                    continue;
                }

                let reason = match parts[1] {
                    "DD" => ConflictReason::BothDeleted,
                    "AU" => ConflictReason::AddedByUs,
                    "UD" => ConflictReason::DeletedByThem,
                    "UA" => ConflictReason::AddedByThem,
                    "DU" => ConflictReason::DeletedByUs,
                    "AA" => ConflictReason::BothAdded,
                    _ => ConflictReason::BothModified,
                };
                changes.push(Change {
                    work_tree: ChangeState::Conflicted,
                    path: parts[10].to_string(),
                    conflict_reason: reason,
                    ..Change::default()
                });
            }

            _ => {}
        }
    }

    changes
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_untracked_and_ordinary_changes_with_spaces_in_paths() {
        let input = b"1 .M N... 100644 100644 100644 aaa bbb a.txt\0? space name.txt\0";
        let changes = parse_status_v2(input);

        assert_eq!(changes.len(), 2);
        assert_eq!(changes[0].path, "a.txt");
        assert_eq!(changes[0].index, ChangeState::None);
        assert_eq!(changes[0].work_tree, ChangeState::Modified);
        assert_eq!(changes[1].path, "space name.txt");
        assert_eq!(changes[1].work_tree, ChangeState::Untracked);
    }

    #[test]
    fn parses_renames_with_original_path_record() {
        let input = b"2 RM N... 100644 100644 100644 aaa bbb R100 moved name.txt\0b.txt\0";
        let changes = parse_status_v2(input);

        assert_eq!(changes.len(), 1);
        assert_eq!(changes[0].index, ChangeState::Renamed);
        assert_eq!(changes[0].work_tree, ChangeState::Modified);
        assert_eq!(changes[0].path, "moved name.txt");
        assert_eq!(changes[0].original_path, "b.txt");
    }

    #[test]
    fn parses_conflicts() {
        let input = b"u UU N... 100644 100644 100644 100644 aaa bbb ccc conflict.txt\0";
        let changes = parse_status_v2(input);

        assert_eq!(changes.len(), 1);
        assert_eq!(changes[0].work_tree, ChangeState::Conflicted);
        assert_eq!(changes[0].conflict_reason, ConflictReason::BothModified);
        assert_eq!(changes[0].path, "conflict.txt");
    }

    #[test]
    fn ignores_branch_headers_and_empty_records() {
        let input = b"# branch.head main\0\0";
        assert!(parse_status_v2(input).is_empty());
    }
}
