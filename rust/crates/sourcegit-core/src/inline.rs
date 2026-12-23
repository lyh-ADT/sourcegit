use std::collections::HashMap;

use unicode_general_category::{get_general_category, GeneralCategory};

/// A changed range inside a paired deleted/added line. Offsets and counts are in UTF-16 code
/// units, matching the C# `TextInlineChange` implementation.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct InlineChange {
    pub deleted_start: i32,
    pub deleted_count: i32,
    pub added_start: i32,
    pub added_count: i32,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum CharCategory {
    Other,
    Letter,
    OtherLetter,
}

#[derive(Debug, Clone)]
struct Chunk {
    hash: i32,
    start: i32,
    size: i32,
    modified: bool,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
enum Edit {
    #[default]
    None,
    DeletedRight,
    DeletedLeft,
    AddedRight,
    AddedLeft,
}

#[derive(Debug, Clone, Copy, Default)]
struct EditResult {
    state: Edit,
    delete_start: i32,
    delete_end: i32,
    add_start: i32,
    add_end: i32,
}

fn category(unit: u16) -> CharCategory {
    let Some(ch) = char::from_u32(unit as u32) else {
        return CharCategory::Other;
    };

    match get_general_category(ch) {
        GeneralCategory::OtherLetter => CharCategory::OtherLetter,
        GeneralCategory::UppercaseLetter
        | GeneralCategory::LowercaseLetter
        | GeneralCategory::TitlecaseLetter
        | GeneralCategory::ModifierLetter
        | GeneralCategory::DecimalNumber => CharCategory::Letter,
        _ => CharCategory::Other,
    }
}

pub fn compare_inline(old_value: &str, new_value: &str) -> Vec<InlineChange> {
    let old_units: Vec<u16> = old_value.encode_utf16().collect();
    let new_units: Vec<u16> = new_value.encode_utf16().collect();

    let mut hashes: HashMap<Vec<u16>, i32> = HashMap::new();
    let mut chunks_old = make_chunks(&mut hashes, &old_units);
    let mut chunks_new = make_chunks(&mut hashes, &new_units);
    let size_old = chunks_old.len() as i32;
    let size_new = chunks_new.len() as i32;
    let max = (size_old + size_new + 4) as usize;
    let mut forward = vec![0i32; max];
    let mut reverse = vec![0i32; max];

    check_modified(
        &mut chunks_old,
        0,
        size_old,
        &mut chunks_new,
        0,
        size_new,
        &mut forward,
        &mut reverse,
    );

    let mut output = Vec::new();
    let mut pos_old = 0i32;
    let mut pos_new = 0i32;
    let mut last: Option<InlineChange> = None;

    loop {
        while pos_old < size_old
            && pos_new < size_new
            && !chunks_old[pos_old as usize].modified
            && !chunks_new[pos_new as usize].modified
        {
            pos_old += 1;
            pos_new += 1;
        }

        let begin_old = pos_old;
        let begin_new = pos_new;
        let mut count_old = 0i32;
        let mut count_new = 0i32;
        while pos_old < size_old && chunks_old[pos_old as usize].modified {
            count_old += chunks_old[pos_old as usize].size;
            pos_old += 1;
        }
        while pos_new < size_new && chunks_new[pos_new as usize].modified {
            count_new += chunks_new[pos_new as usize].size;
            pos_new += 1;
        }

        if count_old + count_new != 0 {
            let diff = InlineChange {
                deleted_start: if count_old > 0 {
                    chunks_old[begin_old as usize].start
                } else {
                    0
                },
                deleted_count: count_old,
                added_start: if count_new > 0 {
                    chunks_new[begin_new as usize].start
                } else {
                    0
                },
                added_count: count_new,
            };

            if let Some(previous) = last.as_mut() {
                let mid_size_old =
                    diff.deleted_start - previous.deleted_start - previous.deleted_count;
                let mid_size_new = diff.added_start - previous.added_start - previous.added_count;
                if mid_size_old == 1 && mid_size_new == 1 {
                    previous.deleted_count += 1 + count_old;
                    previous.added_count += 1 + count_new;
                    if let Some(entry) = output.last_mut() {
                        *entry = *previous;
                    }
                } else {
                    last = Some(diff);
                    output.push(diff);
                }
            } else {
                last = Some(diff);
                output.push(diff);
            }
        }

        if !(pos_old < size_old && pos_new < size_new) {
            break;
        }
    }

    output
}

fn make_chunks(hashes: &mut HashMap<Vec<u16>, i32>, text: &[u16]) -> Vec<Chunk> {
    let mut chunks = Vec::new();
    if text.is_empty() {
        return chunks;
    }

    let mut start = 0usize;
    let mut previous = category(text[0]);
    for index in 1..text.len() {
        let current = category(text[index]);
        if previous != current || current == CharCategory::Other {
            add_chunk(&mut chunks, hashes, &text[start..index], start);
            start = index;
        }
        previous = current;
    }

    if start < text.len() {
        add_chunk(&mut chunks, hashes, &text[start..], start);
    }
    chunks
}

fn add_chunk(
    chunks: &mut Vec<Chunk>,
    hashes: &mut HashMap<Vec<u16>, i32>,
    data: &[u16],
    start: usize,
) {
    let hash = if let Some(hash) = hashes.get(data) {
        *hash
    } else {
        let hash = hashes.len() as i32;
        hashes.insert(data.to_vec(), hash);
        hash
    };

    chunks.push(Chunk {
        hash,
        start: start as i32,
        size: data.len() as i32,
        modified: false,
    });
}

fn check_modified(
    chunks_old: &mut [Chunk],
    mut start_old: i32,
    mut end_old: i32,
    chunks_new: &mut [Chunk],
    mut start_new: i32,
    mut end_new: i32,
    forward: &mut [i32],
    reverse: &mut [i32],
) {
    while start_old < end_old
        && start_new < end_new
        && chunks_old[start_old as usize].hash == chunks_new[start_new as usize].hash
    {
        start_old += 1;
        start_new += 1;
    }

    while start_old < end_old
        && start_new < end_new
        && chunks_old[(end_old - 1) as usize].hash == chunks_new[(end_new - 1) as usize].hash
    {
        end_old -= 1;
        end_new -= 1;
    }

    let len_old = end_old - start_old;
    let len_new = end_new - start_new;
    if len_old > 0 && len_new > 0 {
        let mut result = check_modified_edit(
            chunks_old, start_old, end_old, chunks_new, start_new, end_new, forward, reverse,
        );
        if result.state == Edit::None {
            return;
        }

        if result.state == Edit::DeletedRight && result.delete_start - 1 > start_old {
            result.delete_start -= 1;
            chunks_old[result.delete_start as usize].modified = true;
        } else if result.state == Edit::DeletedLeft && result.delete_end < end_old {
            chunks_old[result.delete_end as usize].modified = true;
            result.delete_end += 1;
        } else if result.state == Edit::AddedRight && result.add_start - 1 > start_new {
            result.add_start -= 1;
            chunks_new[result.add_start as usize].modified = true;
        } else if result.state == Edit::AddedLeft && result.add_end < end_new {
            chunks_new[result.add_end as usize].modified = true;
            result.add_end += 1;
        }

        check_modified(
            chunks_old,
            start_old,
            result.delete_start,
            chunks_new,
            start_new,
            result.add_start,
            forward,
            reverse,
        );
        check_modified(
            chunks_old,
            result.delete_end,
            end_old,
            chunks_new,
            result.add_end,
            end_new,
            forward,
            reverse,
        );
    } else if len_old > 0 {
        for chunk in chunks_old
            .iter_mut()
            .take(end_old as usize)
            .skip(start_old as usize)
        {
            chunk.modified = true;
        }
    } else if len_new > 0 {
        for chunk in chunks_new
            .iter_mut()
            .take(end_new as usize)
            .skip(start_new as usize)
        {
            chunk.modified = true;
        }
    }
}

fn check_modified_edit(
    chunks_old: &[Chunk],
    start_old: i32,
    end_old: i32,
    chunks_new: &[Chunk],
    start_new: i32,
    end_new: i32,
    forward: &mut [i32],
    reverse: &mut [i32],
) -> EditResult {
    let len_old = end_old - start_old;
    let len_new = end_new - start_new;
    let max = len_old + len_new + 1;
    let half = max / 2;
    let delta = len_old - len_new;
    let delta_even = delta % 2 == 0;
    let mut result = EditResult::default();

    forward[(1 + half) as usize] = 0;
    reverse[(1 + half) as usize] = len_old + 1;

    for i in 0..=half {
        let mut j = -i;
        while j <= i {
            let index = j + half;
            let mut o = if j == -i
                || (j != i && forward[(index - 1) as usize] < forward[(index + 1) as usize])
            {
                result.state = Edit::AddedRight;
                forward[(index + 1) as usize]
            } else {
                result.state = Edit::DeletedRight;
                forward[(index - 1) as usize] + 1
            };

            let mut n = o - j;
            let start_x = o;
            let start_y = n;
            while o < len_old
                && n < len_new
                && chunks_old[(o + start_old) as usize].hash
                    == chunks_new[(n + start_new) as usize].hash
            {
                o += 1;
                n += 1;
            }

            forward[index as usize] = o;

            if !delta_even && j - delta >= -i + 1 && j - delta <= i - 1 {
                let rev_index = (j - delta) + half;
                let rev_old = reverse[rev_index as usize];
                let rev_new = rev_old - j;
                if rev_old <= o && rev_new <= n {
                    if i == 0 {
                        result.state = Edit::None;
                    } else {
                        result.delete_start = start_x + start_old;
                        result.delete_end = o + start_old;
                        result.add_start = start_y + start_new;
                        result.add_end = n + start_new;
                    }
                    return result;
                }
            }
            j += 2;
        }

        let mut j = -i;
        while j <= i {
            let index = j + half;
            let mut o = if j == -i
                || (j != i && reverse[(index + 1) as usize] <= reverse[(index - 1) as usize])
            {
                result.state = Edit::DeletedLeft;
                reverse[(index + 1) as usize] - 1
            } else {
                result.state = Edit::AddedLeft;
                reverse[(index - 1) as usize]
            };

            let mut n = o - (j + delta);
            let end_x = o;
            let end_y = n;
            while o > 0
                && n > 0
                && chunks_old[(start_old + o - 1) as usize].hash
                    == chunks_new[(start_new + n - 1) as usize].hash
            {
                o -= 1;
                n -= 1;
            }

            reverse[index as usize] = o;

            if delta_even && j + delta >= -i && j + delta <= i {
                let forward_index = (j + delta) + half;
                let for_old = forward[forward_index as usize];
                let for_new = for_old - (j + delta);
                if for_old >= o && for_new >= n {
                    if i == 0 {
                        result.state = Edit::None;
                    } else {
                        result.delete_start = o + start_old;
                        result.delete_end = end_x + start_old;
                        result.add_start = n + start_new;
                        result.add_end = end_y + start_new;
                    }
                    return result;
                }
            }
            j += 2;
        }
    }

    result.state = Edit::None;
    result
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn compares_simple_words() {
        let changes = compare_inline("abc def", "abc deg");
        assert_eq!(
            changes,
            vec![InlineChange {
                deleted_start: 4,
                deleted_count: 3,
                added_start: 4,
                added_count: 3,
            }]
        );
    }

    #[test]
    fn groups_cjk_characters() {
        let changes = compare_inline("你好，世界", "你好，朋友");
        assert!(!changes.is_empty());
        assert_eq!(changes[0].deleted_count + changes[0].added_count, 4);
    }

    #[test]
    fn merges_changes_separated_by_one_equal_character() {
        let changes = compare_inline("Привет мир 😀 café", "Привет мир 😃 cafe");
        assert_eq!(
            changes,
            vec![InlineChange {
                deleted_start: 12,
                deleted_count: 6,
                added_start: 12,
                added_count: 6,
            }]
        );
    }
}
