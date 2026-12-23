using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;

namespace SourceGit.ViewModels
{
    public class WorkingCopy : ObservableObject
    {
        public Repository Repository
        {
            get => _repo;
        }

        public ObservableCollection<Models.Changelist> Changelists { get; } = new ObservableCollection<Models.Changelist>();

        public bool CanRemoveChangelist => Changelists.Count > 1;

        public bool CanUndoMarkResolved => _resolvedSnapshots.Count > 0;

        public bool CanPartiallySelect(Models.Change change)
        {
            return change != null && !change.IsConflicted;
        }

        public bool IsPartialLineIncluded(Models.Change change, Models.TextDiff diff, Models.TextDiffLine line)
        {
            if (!CanPartiallySelect(change) || line == null || diff == null)
                return true;

            var selection = FindPartialSelection(change.Path, diff);
            if (selection == null)
                return true;

            if (line.Type == Models.TextDiffLineType.Added)
                return !selection.ExcludedAdditions.Contains(line.NewLineNumber);

            if (line.Type == Models.TextDiffLineType.Deleted)
                return !selection.ExcludedDeletions.Contains(line.OldLineNumber);

            return true;
        }

        public bool? GetPartialHunkSelection(Models.Change change, Models.TextDiff diff, int hunkStart, int hunkEnd)
        {
            if (!CanPartiallySelect(change) || diff == null)
                return true;

            var selection = FindPartialSelection(change.Path, diff);
            var total = 0;
            var included = 0;
            for (var i = hunkStart; i <= hunkEnd && i < diff.Lines.Count; i++)
            {
                var line = diff.Lines[i];
                if (line.Type == Models.TextDiffLineType.Added)
                {
                    total++;
                    if (selection == null || !selection.ExcludedAdditions.Contains(line.NewLineNumber))
                        included++;
                }
                else if (line.Type == Models.TextDiffLineType.Deleted)
                {
                    total++;
                    if (selection == null || !selection.ExcludedDeletions.Contains(line.OldLineNumber))
                        included++;
                }
            }

            if (total == 0 || included == total)
                return true;

            return included == 0 ? false : null;
        }

        public bool HasPartialExclusions(Models.Change change, Models.TextDiff diff)
        {
            if (!CanPartiallySelect(change) || diff == null)
                return false;

            return FindPartialSelection(change.Path, diff)?.HasExclusions == true;
        }

        public void TogglePartialHunk(Models.Change change, Models.TextDiff diff, int hunkStart, int hunkEnd)
        {
            if (!CanPartiallySelect(change) || diff == null)
                return;

            var total = 0;
            var included = 0;
            for (var i = hunkStart; i <= hunkEnd && i < diff.Lines.Count; i++)
            {
                var line = diff.Lines[i];
                if (line.Type == Models.TextDiffLineType.Added)
                {
                    total++;
                    if (IsPartialLineIncluded(change, diff, line))
                        included++;
                }
                else if (line.Type == Models.TextDiffLineType.Deleted)
                {
                    total++;
                    if (IsPartialLineIncluded(change, diff, line))
                        included++;
                }
            }

            if (total == 0)
                return;

            var state = GetOrCreatePartialSelection(change, diff);
            var excludeAll = included == total;
            for (var i = hunkStart; i <= hunkEnd && i < diff.Lines.Count; i++)
            {
                var line = diff.Lines[i];
                if (line.Type == Models.TextDiffLineType.Added)
                {
                    if (excludeAll)
                        state.ExcludedAdditions.Add(line.NewLineNumber);
                    else
                        state.ExcludedAdditions.Remove(line.NewLineNumber);
                }
                else if (line.Type == Models.TextDiffLineType.Deleted)
                {
                    if (excludeAll)
                        state.ExcludedDeletions.Add(line.OldLineNumber);
                    else
                        state.ExcludedDeletions.Remove(line.OldLineNumber);
                }
            }

            CleanupPartialSelection(change.Path, state);
        }

        public void TogglePartialLine(Models.Change change, Models.TextDiff diff, Models.TextDiffLine line)
        {
            if (!CanPartiallySelect(change) || diff == null || line == null)
                return;

            if (line.Type != Models.TextDiffLineType.Added && line.Type != Models.TextDiffLineType.Deleted)
                return;

            var state = GetOrCreatePartialSelection(change, diff);
            if (line.Type == Models.TextDiffLineType.Added)
            {
                if (!state.ExcludedAdditions.Remove(line.NewLineNumber))
                    state.ExcludedAdditions.Add(line.NewLineNumber);
            }
            else
            {
                if (!state.ExcludedDeletions.Remove(line.OldLineNumber))
                    state.ExcludedDeletions.Add(line.OldLineNumber);
            }

            CleanupPartialSelection(change.Path, state);
        }

        public Models.Changelist ActiveChangelist
        {
            get => _activeChangelist;
            set
            {
                if (value == null || ReferenceEquals(value, _activeChangelist) || !Changelists.Contains(value))
                    return;

                _activeChangelist = value;
                SaveChangelists();
                OnPropertyChanged();

                if (!_isLoadingData)
                {
                    _isLoadingData = true;
                    RefreshActiveChangelist(null);
                    _isLoadingData = false;
                    UpdateDetail();
                }
            }
        }

        public bool IncludeUntracked
        {
            get => _repo.IncludeUntracked;
            set
            {
                if (_repo.IncludeUntracked != value)
                {
                    _repo.IncludeUntracked = value;
                    OnPropertyChanged();
                }
            }
        }

        public bool HasRemotes
        {
            get => _hasRemotes;
            set => SetProperty(ref _hasRemotes, value);
        }

        public bool HasUnsolvedConflicts
        {
            get => _hasUnsolvedConflicts;
            set => SetProperty(ref _hasUnsolvedConflicts, value);
        }

        public bool CanSwitchBranchDirectly
        {
            get;
            set;
        } = true;

        public InProgressContext InProgressContext
        {
            get => _inProgressContext;
            private set => SetProperty(ref _inProgressContext, value);
        }

        public bool IsCommitting
        {
            get => _isCommitting;
            private set
            {
                if (SetProperty(ref _isCommitting, value))
                    _repo.NotifyIsSkippingOrAbortingMergeChanged();
            }
        }

        public bool EnableSignOff
        {
            get => _repo.UIStates.EnableSignOffForCommit;
            set => _repo.UIStates.EnableSignOffForCommit = value;
        }

        public bool NoVerifyOnCommit
        {
            get => _repo.UIStates.NoVerifyOnCommit;
            set => _repo.UIStates.NoVerifyOnCommit = value;
        }

        public bool UseAmend
        {
            get => _useAmend;
            set
            {
                if (SetProperty(ref _useAmend, value))
                {
                    if (value)
                    {
                        var currentBranch = _repo.CurrentBranch;
                        if (currentBranch == null)
                        {
                            _repo.SendNotification("No commits to amend!!!", true);
                            _useAmend = false;
                            OnPropertyChanged();
                            return;
                        }

                        CommitMessage = new Commands.QueryCommitFullMessage(_repo.FullPath, currentBranch.Head).GetResult();
                    }
                    else
                    {
                        CommitMessage = string.Empty;
                        ResetAuthor = false;
                    }
                }
            }
        }

        public bool ResetAuthor
        {
            get => _resetAuthor;
            set => SetProperty(ref _resetAuthor, value);
        }

        public string Filter
        {
            get => _filter;
            set
            {
                if (SetProperty(ref _filter, value))
                {
                    if (_isLoadingData)
                        return;

                    _isLoadingData = true;
                    VisibleUnstaged = GetVisibleChanges(_unstaged);
                    SelectedUnstaged = new(null);
                    _isLoadingData = false;
                    UpdateDetail();
                }
            }
        }

        public List<Models.Change> Unstaged
        {
            get => _unstaged;
            private set
            {
                if (SetProperty(ref _unstaged, value))
                    OnPropertyChanged(nameof(UnstagedCountInfo));
            }
        }

        public List<Models.Change> VisibleUnstaged
        {
            get => _visibleUnstaged;
            private set
            {
                if (SetProperty(ref _visibleUnstaged, value))
                    OnPropertyChanged(nameof(UnstagedCountInfo));
            }
        }

        /// <summary>
        ///     Kept for AI commit-message helpers and templates. These are the files checked
        ///     for the next commit in the active changelist.
        /// </summary>
        public List<Models.Change> Staged => GetCheckedChanges();

        public string UnstagedCountInfo
        {
            get => string.IsNullOrEmpty(_filter) ? $"({_unstaged.Count})" : $"({_visibleUnstaged.Count}/{_unstaged.Count})";
        }

        public ChangeSelection SelectedUnstaged
        {
            get => _selectedUnstaged;
            set
            {
                if (SetProperty(ref _selectedUnstaged, value))
                {
                    if (!_isLoadingData)
                        UpdateDetail();
                }
            }
        }

        public object DetailContext
        {
            get => _detailContext;
            private set => SetProperty(ref _detailContext, value);
        }

        public string CommitMessage
        {
            get => _commitMessage;
            set => SetProperty(ref _commitMessage, value);
        }

        public WorkingCopy(Repository repo)
        {
            _repo = repo;

            var states = repo.UIStates;
            var source = states.Changelists ?? new List<Models.Changelist>();
            foreach (var cl in source)
            {
                MakeChangelistValid(cl, false);
                Changelists.Add(cl);
            }

            EnsureChangelistsValid();

            var activeId = states.ActiveChangelistId;
            _activeChangelist = Changelists.FirstOrDefault(x => x.Id.Equals(activeId, StringComparison.Ordinal)) ?? Changelists[0];

            foreach (var snapshot in Commands.ConflictSnapshots.LoadAll(_repo.GitDir).OrderByDescending(x => x.CreatedAt, StringComparer.Ordinal))
            {
                if (_resolvedSnapshots.ContainsKey(snapshot.Path))
                    Commands.ConflictSnapshots.Delete(_repo.GitDir, snapshot);
                else
                    _resolvedSnapshots[snapshot.Path] = snapshot;
            }
        }

        public void SetData(List<Models.Change> changes)
        {
            // Remember checkbox state before rebuilding the combined list.
            foreach (var c in _allChanges)
                _checkedByPath[c.Path] = c.IsChecked;

            var combined = BuildCombinedChanges(changes);
            foreach (var c in combined)
            {
                if (_checkedByPath.TryGetValue(c.Path, out var isChecked))
                    c.IsChecked = isChecked;
                else
                    _checkedByPath[c.Path] = c.IsChecked;
            }

            if (_allChanges.Count == combined.Count && !IsChanged(_allChanges, combined))
            {
                UpdateInProgressState();
                return;
            }

            var selectedPaths = new HashSet<string>();
            if (_selectedUnstaged is { Count: > 0 })
            {
                foreach (var c in _selectedUnstaged.Changes)
                    selectedPaths.Add(c.Path);
            }

            _allChanges = combined;

            if (EnsureChangelistsValid())
                SaveChangelists();

            SyncChangelistAssignments(combined);
            UpdateStatusFlags();

            _isLoadingData = true;
            RefreshActiveChangelist(selectedPaths);
            _isLoadingData = false;

            // Surface the first conflict so that it is visible even when it belongs to
            // another changelist.
            if (_selectedUnstaged is not { Count: > 0 } && _allChanges.Exists(x => x.IsConflicted))
            {
                var conflict = GetActiveChangelistChanges().Find(x => x.IsConflicted) ??
                    _allChanges.Find(x => x.IsConflicted);

                if (conflict != null)
                {
                    var owner = FindChangelistContaining(conflict.Path);
                    if (owner != null && !ReferenceEquals(owner, _activeChangelist))
                    {
                        _activeChangelist = owner;
                        _repo.UIStates.ActiveChangelistId = owner.Id;
                        OnPropertyChanged(nameof(ActiveChangelist));
                        _isLoadingData = true;
                        RefreshActiveChangelist(null);
                        _isLoadingData = false;
                    }

                    _isLoadingData = true;
                    SelectedUnstaged = new(new List<Models.Change> { conflict });
                    _isLoadingData = false;
                }
            }

            UpdateInProgressState();
            UpdateDetail();
        }

        public void CreateChangelist()
        {
            var index = 1;
            string name;
            do
            {
                name = NewChangelistName(index++);
            }
            while (Changelists.FirstOrDefault(x => x.Name.Equals(name, StringComparison.Ordinal)) != null);

            var changelist = new Models.Changelist()
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = name,
            };

            Changelists.Add(changelist);
            ActiveChangelist = changelist;
            SaveChangelists();
            OnPropertyChanged(nameof(CanRemoveChangelist));
        }

        public void RemoveChangelist()
        {
            if (Changelists.Count <= 1)
                return;

            var target = Changelists.FirstOrDefault(x => !ReferenceEquals(x, _activeChangelist)) ?? Changelists[0];
            foreach (var path in _activeChangelist.Files)
            {
                if (!target.Files.Contains(path))
                    target.Files.Add(path);
            }

            var removed = _activeChangelist;
            Changelists.Remove(removed);
            _activeChangelist = null;
            ActiveChangelist = target;
            SaveChangelists();
            OnPropertyChanged(nameof(CanRemoveChangelist));
        }

        public void MoveChangesToChangelist(List<Models.Change> changes, Models.Changelist target)
        {
            if (changes == null || target == null || !Changelists.Contains(target))
                return;

            var dirty = false;
            foreach (var change in changes)
            {
                foreach (var cl in Changelists)
                {
                    if (cl.Files.Remove(change.Path))
                        dirty = true;
                    if (!string.IsNullOrEmpty(change.OriginalPath) && cl.Files.Remove(change.OriginalPath))
                        dirty = true;
                }

                if (!target.Files.Contains(change.Path))
                {
                    target.Files.Add(change.Path);
                    dirty = true;
                }
            }

            if (!dirty)
                return;

            SaveChangelists();

            if (!ReferenceEquals(target, _activeChangelist))
            {
                // The moved files are no longer visible in the current changelist.
                var selectedPaths = new HashSet<string>();
                if (_selectedUnstaged is { Count: > 0 })
                {
                    foreach (var c in _selectedUnstaged.Changes)
                    {
                        if (!changes.Contains(c))
                            selectedPaths.Add(c.Path);
                    }
                }

                _isLoadingData = true;
                RefreshActiveChangelist(selectedPaths);
                _isLoadingData = false;
                UpdateDetail();
            }
        }

        public async Task UseTheirsAsync(List<Models.Change> changes)
        {
            using var lockWatcher = _repo.LockWatcher();

            var files = new List<string>();
            var needStage = new List<string>();
            var log = _repo.CreateLog("Use Theirs");

            foreach (var change in changes)
            {
                if (!change.IsConflicted)
                    continue;

                if (change.ConflictReason is Models.ConflictReason.BothDeleted or Models.ConflictReason.DeletedByThem or Models.ConflictReason.AddedByUs)
                {
                    var fullpath = Path.Combine(_repo.FullPath, change.Path);
                    if (File.Exists(fullpath))
                        File.Delete(fullpath);

                    needStage.Add(change.Path);
                }
                else
                {
                    files.Add(change.Path);
                }
            }

            if (files.Count > 0)
            {
                var succ = await new Commands.Checkout(_repo.FullPath).Use(log).UseTheirsAsync(files);
                if (succ)
                    needStage.AddRange(files);
            }

            if (needStage.Count > 0)
            {
                var pathSpecFile = Path.GetTempFileName();
                await File.WriteAllLinesAsync(pathSpecFile, needStage);
                await new Commands.Add(_repo.FullPath, pathSpecFile).Use(log).ExecAsync();
                File.Delete(pathSpecFile);
            }

            log.Complete();
            _repo.MarkWorkingCopyDirtyManually();
        }

        public async Task UseMineAsync(List<Models.Change> changes)
        {
            using var lockWatcher = _repo.LockWatcher();

            var files = new List<string>();
            var needStage = new List<string>();
            var log = _repo.CreateLog("Use Mine");

            foreach (var change in changes)
            {
                if (!change.IsConflicted)
                    continue;

                if (change.ConflictReason is Models.ConflictReason.BothDeleted or Models.ConflictReason.DeletedByUs or Models.ConflictReason.AddedByThem)
                {
                    var fullpath = Path.Combine(_repo.FullPath, change.Path);
                    if (File.Exists(fullpath))
                        File.Delete(fullpath);

                    needStage.Add(change.Path);
                }
                else
                {
                    files.Add(change.Path);
                }
            }

            if (files.Count > 0)
            {
                var succ = await new Commands.Checkout(_repo.FullPath).Use(log).UseMineAsync(files);
                if (succ)
                    needStage.AddRange(files);
            }

            if (needStage.Count > 0)
            {
                var pathSpecFile = Path.GetTempFileName();
                await File.WriteAllLinesAsync(pathSpecFile, needStage);
                await new Commands.Add(_repo.FullPath, pathSpecFile).Use(log).ExecAsync();
                File.Delete(pathSpecFile);
            }

            log.Complete();
            _repo.MarkWorkingCopyDirtyManually();
        }

        public async Task<bool> UseExternalMergeToolAsync(Models.Change change)
        {
            return await new Commands.MergeTool(_repo.FullPath, change?.Path).OpenAsync();
        }

        public async Task MarkResolvedAsync(List<Models.Change> changes)
        {
            var paths = new List<string>();
            foreach (var change in changes)
            {
                if (!change.IsConflicted)
                    continue;

                // Delete/modify and similar conflicts must be resolved by explicitly
                // choosing one side (Use Mine/Theirs). Only text conflicts that the user
                // edited (or generated with the built-in merge editor) can be marked as
                // resolved directly.
                if (change.ConflictReason is not (Models.ConflictReason.BothAdded or Models.ConflictReason.BothModified))
                    continue;

                var state = await new Commands.QueryConflictFileState(_repo.FullPath, change).GetResultAsync();
                if (state == Models.ConflictFileState.Resolved)
                    paths.Add(change.Path);
            }

            if (paths.Count == 0)
            {
                _repo.SendNotification("No manually resolved text conflict was selected!", true);
                return;
            }

            using var lockWatcher = _repo.LockWatcher();
            var log = _repo.CreateLog("Mark Resolved");

            var snapshots = new List<Models.ConflictSnapshot>();
            foreach (var path in paths)
            {
                var snapshot = await Commands.ConflictSnapshots.CaptureAsync(_repo.FullPath, path, log);
                if (snapshot == null)
                {
                    _repo.SendNotification($"Failed to snapshot the conflict state for '{path}'. Nothing was marked as resolved.", true);
                    log.Complete();
                    return;
                }

                snapshots.Add(snapshot);
            }

            var pathSpecFile = Path.GetTempFileName();
            await File.WriteAllLinesAsync(pathSpecFile, paths);
            var succ = await new Commands.Add(_repo.FullPath, pathSpecFile).Use(log).ExecAsync();
            File.Delete(pathSpecFile);
            log.Complete();

            if (!succ)
                return;

            foreach (var snapshot in snapshots)
            {
                if (_resolvedSnapshots.TryGetValue(snapshot.Path, out var oldSnapshot))
                    Commands.ConflictSnapshots.Delete(_repo.GitDir, oldSnapshot);

                Commands.ConflictSnapshots.Save(_repo.GitDir, snapshot);
                _resolvedSnapshots[snapshot.Path] = snapshot;
            }

            OnPropertyChanged(nameof(CanUndoMarkResolved));
            _repo.SendNotification("Marked as resolved. Use the Undo button in the Local Changes toolbar to restore the conflict state.");
            _repo.MarkWorkingCopyDirtyManually();
        }

        public async Task UndoMarkResolvedAsync()
        {
            if (_resolvedSnapshots.Count == 0)
                return;

            using var lockWatcher = _repo.LockWatcher();
            var log = _repo.CreateLog("Undo Mark Resolved");
            var snapshots = _resolvedSnapshots.Values.OrderByDescending(x => x.CreatedAt, StringComparer.Ordinal).ToList();
            var restored = 0;
            var stale = 0;
            var failed = 0;

            foreach (var snapshot in snapshots)
            {
                var result = await Commands.ConflictSnapshots.RestoreAsync(_repo.FullPath, snapshot, log);
                if (result == Commands.ConflictRestoreResult.Success)
                {
                    ForgetResolvedSnapshot(snapshot);
                    restored++;
                }
                else if (result == Commands.ConflictRestoreResult.Stale)
                {
                    ForgetResolvedSnapshot(snapshot);
                    stale++;
                }
                else
                {
                    failed++;
                }
            }

            log.Complete();
            if (restored > 0)
                _repo.MarkWorkingCopyDirtyManually();

            if (failed > 0)
                _repo.SendNotification("Some resolved conflicts could not be restored. Their snapshots were kept.", true);
            else if (stale > 0)
                _repo.SendNotification("Some conflict snapshots were discarded because HEAD changed.", true);
        }

        public void UseExternalDiffTool(Models.Change change)
        {
            new Commands.DiffTool(_repo.FullPath, Models.DiffOption.Combined(change)).Open();
        }

        public async Task ContinueMergeAsync()
        {
            if (_inProgressContext != null)
            {
                using var lockWatcher = _repo.LockWatcher();
                IsCommitting = true;

                var mergeMsgFile = Path.Combine(_repo.GitDir, "MERGE_MSG");
                if (File.Exists(mergeMsgFile) && !string.IsNullOrWhiteSpace(_commitMessage))
                    await File.WriteAllTextAsync(mergeMsgFile, _commitMessage);

                var log = _repo.CreateLog($"Continue {_inProgressContext.Name}");
                await _inProgressContext.ContinueAsync(log);
                log.Complete();

                CommitMessage = string.Empty;
                IsCommitting = false;
            }
            else
            {
                _repo.MarkWorkingCopyDirtyManually();
            }
        }

        public async Task SkipMergeAsync()
        {
            if (_inProgressContext != null)
            {
                using var lockWatcher = _repo.LockWatcher();
                IsCommitting = true;

                var log = _repo.CreateLog($"Skip {_inProgressContext.Name}");
                await _inProgressContext.SkipAsync(log);
                log.Complete();

                ClearResolvedSnapshots();

                CommitMessage = string.Empty;
                IsCommitting = false;
            }
            else
            {
                _repo.MarkWorkingCopyDirtyManually();
            }
        }

        public async Task AbortMergeAsync()
        {
            if (_inProgressContext != null)
            {
                using var lockWatcher = _repo.LockWatcher();
                IsCommitting = true;

                var log = _repo.CreateLog($"Abort {_inProgressContext.Name}");
                await _inProgressContext.AbortAsync(log);
                log.Complete();

                ClearResolvedSnapshots();

                CommitMessage = string.Empty;
                IsCommitting = false;
            }
            else
            {
                _repo.MarkWorkingCopyDirtyManually();
            }
        }

        public void ApplyCommitMessageTemplate(Models.CommitTemplate tmpl)
        {
            CommitMessage = tmpl.Apply(_repo.CurrentBranch, GetCheckedChanges());
        }

        public async Task ClearCommitMessageHistoryAsync()
        {
            var sure = await App.AskConfirmAsync(App.Text("WorkingCopy.ClearCommitHistories.Confirm"));
            if (sure)
                _repo.UIStates.RecentCommitMessages.Clear();
        }

        public async Task CommitAsync(bool autoPush)
        {
            if (string.IsNullOrWhiteSpace(_commitMessage))
                return;

            if (!_repo.CanCreatePopup())
            {
                _repo.SendNotification("Repository has an unfinished job! Please wait!", true);
                return;
            }

            if (InProgressContext != null)
            {
                _repo.SendNotification("An operation is in progress. Please continue or abort it first!", true);
                return;
            }

            if (HasUnsolvedConflicts)
            {
                _repo.SendNotification("Unsolved conflict(s) must be resolved before committing!", true);
                return;
            }

            var selected = GetCheckedChanges();

            if (_repo.CurrentBranch is { IsDetachedHead: true })
            {
                var msg = App.Text("WorkingCopy.ConfirmCommitWithDetachedHead");
                var sure = await App.AskConfirmAsync(msg);
                if (!sure)
                    return;
            }

            if (selected.Count == 0 && !_useAmend)
            {
                var sure = await App.AskConfirmAsync(App.Text("ConfirmEmptyCommit.NoLocalChanges"));
                if (!sure)
                    return;
            }

            using var lockWatcher = _repo.LockWatcher();
            IsCommitting = true;
            _repo.UIStates.AddRecentCommitMessage(_commitMessage);

            var log = _repo.CreateLog("Commit");
            var plan = selected.Count > 0 ? await PrepareCommitPlanAsync(selected) : new CommitPlan();
            if (!string.IsNullOrEmpty(plan.Error))
            {
                log.Complete();
                IsCommitting = false;
                _repo.SendNotification(plan.Error, true);
                return;
            }

            if (plan.Changes.Count == 0 && selected.Count > 0 && !_useAmend)
            {
                log.Complete();
                IsCommitting = false;
                _repo.SendNotification("No hunks or lines are selected for commit!", true);
                return;
            }

            var succ = await CommitSelectedAsync(plan, log);
            log.Complete();

            if (succ)
            {
                ClearResolvedSnapshots();
                UseAmend = false;
                CommitMessage = string.Empty;

                if (autoPush && _repo.Remotes.Count > 0)
                {
                    Models.Branch pushBranch = null;
                    if (_repo.CurrentBranch == null)
                    {
                        var currentBranchName = await new Commands.QueryCurrentBranch(_repo.FullPath).GetResultAsync();
                        pushBranch = new Models.Branch() { Name = currentBranchName };
                    }

                    if (_repo.CanCreatePopup())
                        await _repo.ShowAndStartPopupAsync(new Push(_repo, pushBranch));
                }
            }

            _repo.MarkBranchesDirtyManually();
            _repo.RefreshSubmodules();
            IsCommitting = false;

            if (succ)
                _repo.MarkWorkingCopyDirtyManually();
        }

        public void DiscardAllChanges()
        {
            if (_repo.CanCreatePopup())
                _repo.ShowPopup(new Discard(_repo));
        }

        public void Discard(List<Models.Change> changes, Models.Change next)
        {
            if (_repo.CanCreatePopup())
                _repo.ShowPopup(new Discard(_repo, changes, next));
        }

        public void ClearFilter()
        {
            Filter = string.Empty;
        }

        public void PersistChangelists()
        {
            SaveChangelists();
        }

        private async Task<bool> CommitSelectedAsync(CommitPlan plan, CommandLog log)
        {
            var succ = await Commands.ChangelistCommit.CommitAsync(
                _repo.FullPath,
                plan.Changes,
                _commitMessage,
                EnableSignOff,
                NoVerifyOnCommit,
                _useAmend,
                _resetAuthor,
                log,
                plan.PartialContents);

            if (succ)
            {
                foreach (var change in plan.Changes)
                {
                    _partialSelections.Remove(change.Path);
                    if (plan.PartialPaths.Contains(change.Path))
                    {
                        // The file still has uncommitted hunks/lines. Keep its checkbox and
                        // changelist assignment so the remaining changes stay in the same list.
                        continue;
                    }

                    var paths = new List<string>() { change.Path };
                    if (!string.IsNullOrEmpty(change.OriginalPath))
                        paths.Add(change.OriginalPath);
                    RemoveCommittedPaths(paths);
                }
            }

            return succ;
        }

        private void RemoveCommittedPaths(List<string> paths)
        {
            var dirty = false;
            foreach (var path in paths)
            {
                _checkedByPath.Remove(path);
                foreach (var cl in Changelists)
                {
                    if (cl.Files.Remove(path))
                        dirty = true;
                }
            }

            if (dirty)
                SaveChangelists();
        }

        private Models.PartialSelection FindPartialSelection(string path, Models.TextDiff diff)
        {
            if (_partialSelections.TryGetValue(path, out var state) &&
                string.Equals(state.OldHash, diff.OldHash, StringComparison.Ordinal) &&
                string.Equals(state.NewHash, diff.NewHash, StringComparison.Ordinal))
                return state;

            return null;
        }

        private Models.PartialSelection GetOrCreatePartialSelection(Models.Change change, Models.TextDiff diff)
        {
            var state = FindPartialSelection(change.Path, diff);
            if (state != null)
                return state;

            state = new Models.PartialSelection()
            {
                OldHash = diff.OldHash,
                NewHash = diff.NewHash,
            };
            _partialSelections[change.Path] = state;
            return state;
        }

        private void CleanupPartialSelection(string path, Models.PartialSelection state)
        {
            if (!state.HasExclusions)
                _partialSelections.Remove(path);
        }

        private async Task<CommitPlan> PrepareCommitPlanAsync(List<Models.Change> selected)
        {
            var plan = new CommitPlan();
            foreach (var change in selected)
            {
                if (!_partialSelections.TryGetValue(change.Path, out _))
                {
                    plan.Changes.Add(change);
                    continue;
                }

                if (!CanPartiallySelect(change))
                {
                    plan.Error = $"The hunk/line selection for '{change.Path}' is no longer valid. Please reopen the file and try again.";
                    return plan;
                }

                var diffCommand = new Commands.Diff(_repo.FullPath, Models.DiffOption.Combined(change), 0, false, false);
                var latest = await diffCommand
                    .ReadAsync()
                    .ConfigureAwait(false);
                var diff = latest?.TextDiff;
                var state = diff == null ? null : FindPartialSelection(change.Path, diff);
                if (state == null)
                {
                    plan.Error = $"'{change.Path}' changed after its hunks/lines were selected. Please reopen the file, reselect the hunks/lines and try again.";
                    return plan;
                }

                var includedAny = false;
                var excludedAny = false;
                foreach (var line in diff.Lines)
                {
                    if (line.Type == Models.TextDiffLineType.Added)
                    {
                        if (state.ExcludedAdditions.Contains(line.NewLineNumber))
                            excludedAny = true;
                        else
                            includedAny = true;
                    }
                    else if (line.Type == Models.TextDiffLineType.Deleted)
                    {
                        if (state.ExcludedDeletions.Contains(line.OldLineNumber))
                            excludedAny = true;
                        else
                            includedAny = true;
                    }
                }

                if (!includedAny && !excludedAny)
                {
                    // No changed text lines (for example a mode-only change); use the full file.
                    plan.Changes.Add(change);
                    continue;
                }

                if (!includedAny)
                    continue;

                plan.Changes.Add(change);
                if (!excludedAny)
                    continue;

                byte[] oldContent;
                if (change.WorkTree == Models.ChangeState.Untracked)
                {
                    oldContent = [];
                }
                else
                {
                    var oldPath = string.IsNullOrEmpty(change.OriginalPath) ? change.Path : change.OriginalPath;
                    oldContent = await Commands.QueryBlobContent.RunAsync(_repo.FullPath, "HEAD", oldPath).ConfigureAwait(false);
                    if (oldContent == null && change.WorkTree == Models.ChangeState.Added)
                    {
                        // New file in a repository without a HEAD file for this path.
                        oldContent = [];
                    }
                    else if (oldContent == null)
                    {
                        plan.Error = $"Failed to read the HEAD version of '{oldPath}' for the partial commit.";
                        return plan;
                    }
                }

                var target = Models.PartialChangeBuilder.Build(oldContent, diff, state.ExcludedAdditions, state.ExcludedDeletions);
                if (Commands.RustSidecar.IsEnabled && diffCommand.RawOutput != null)
                {
                    var rustTarget = await Commands.RustSidecar.TryBuildPartialAsync(
                        oldContent,
                        diffCommand.RawOutput,
                        state.ExcludedAdditions,
                        state.ExcludedDeletions).ConfigureAwait(false);
                    if (rustTarget != null)
                        target = rustTarget;
                }

                var worktreeFile = Path.Combine(_repo.FullPath, change.Path);
                if (change.WorkTree == Models.ChangeState.Deleted)
                {
                    // A partial deletion commits a shortened version of the HEAD file. The
                    // working tree stays deleted; the remaining deletion is shown afterwards.
                    plan.PartialContents[change.Path] = target;
                    plan.PartialPaths.Add(change.Path);
                    continue;
                }

                if (!File.Exists(worktreeFile))
                {
                    plan.Error = $"'{change.Path}' no longer exists in the working tree. Please reselect the hunks/lines and try again.";
                    return plan;
                }

                var current = await File.ReadAllBytesAsync(worktreeFile).ConfigureAwait(false);
                if (target.AsSpan().SequenceEqual(current))
                    continue;

                plan.PartialContents[change.Path] = target;
                plan.PartialPaths.Add(change.Path);
            }

            return plan;
        }

        private List<Models.Change> GetVisibleChanges(List<Models.Change> changes)
        {
            if (string.IsNullOrEmpty(_filter))
                return changes;

            var visible = new List<Models.Change>();
            foreach (var c in changes)
            {
                if (c.Path.Contains(_filter, StringComparison.OrdinalIgnoreCase))
                    visible.Add(c);
            }

            return visible;
        }

        private List<Models.Change> GetActiveChangelistChanges()
        {
            var active = _activeChangelist;
            if (active == null)
                return new List<Models.Change>();

            var files = new HashSet<string>(active.Files, StringComparer.Ordinal);
            var changes = new List<Models.Change>();
            foreach (var c in _allChanges)
            {
                if (files.Contains(c.Path) || (!string.IsNullOrEmpty(c.OriginalPath) && files.Contains(c.OriginalPath)))
                    changes.Add(c);
            }

            return changes;
        }

        private List<Models.Change> GetCheckedChanges()
        {
            var changes = GetActiveChangelistChanges();
            var checkedChanges = new List<Models.Change>();
            foreach (var c in changes)
            {
                if (c.IsChecked)
                    checkedChanges.Add(c);
            }

            return checkedChanges;
        }

        private void RefreshActiveChangelist(HashSet<string> selectedPaths)
        {
            var active = GetActiveChangelistChanges();
            var visible = GetVisibleChanges(active);
            var selected = new List<Models.Change>();

            if (selectedPaths is { Count: > 0 })
            {
                foreach (var c in visible)
                {
                    if (selectedPaths.Contains(c.Path))
                        selected.Add(c);
                }
            }

            Unstaged = active;
            VisibleUnstaged = visible;
            SelectedUnstaged = new(selected);
        }

        private void UpdateStatusFlags()
        {
            HasUnsolvedConflicts = _allChanges.Exists(x => x.IsConflicted);

            var canSwitchDirectly = true;
            foreach (var c in _allChanges)
            {
                if (c.WorkTree == Models.ChangeState.Untracked || c.WorkTree == Models.ChangeState.Added)
                    continue;

                canSwitchDirectly = false;
                break;
            }

            CanSwitchBranchDirectly = canSwitchDirectly;
        }

        private static List<Models.Change> BuildCombinedChanges(List<Models.Change> changes)
        {
            var combined = new List<Models.Change>();
            foreach (var c in changes)
            {
                if (c.IsConflicted)
                {
                    combined.Add(new Models.Change()
                    {
                        Path = c.Path,
                        OriginalPath = c.OriginalPath,
                        ConflictReason = c.ConflictReason,
                        WorkTree = Models.ChangeState.Conflicted,
                        Index = Models.ChangeState.None,
                    });
                    continue;
                }

                Models.ChangeState state;
                if (c.Index == Models.ChangeState.Added && c.WorkTree == Models.ChangeState.Deleted)
                    continue; // added in index but removed from worktree: no net change against HEAD
                else if (c.Index == Models.ChangeState.Added)
                    state = Models.ChangeState.Added;
                else if (c.Index is Models.ChangeState.Renamed or Models.ChangeState.Copied)
                    state = c.Index;
                else if (c.WorkTree != Models.ChangeState.None)
                    state = c.WorkTree;
                else
                    state = c.Index;

                if (state == Models.ChangeState.None)
                    continue;

                combined.Add(new Models.Change()
                {
                    Path = c.Path,
                    OriginalPath = c.OriginalPath,
                    WorkTree = state,
                    Index = Models.ChangeState.None,
                });
            }

            return combined;
        }

        private Models.Changelist FindChangelistContaining(string path)
        {
            if (string.IsNullOrEmpty(path))
                return null;

            foreach (var cl in Changelists)
            {
                if (cl.Files.Contains(path))
                    return cl;
            }

            return null;
        }

        private void SyncChangelistAssignments(List<Models.Change> changes)
        {
            var dirty = false;
            foreach (var change in changes)
            {
                var oldPath = change.OriginalPath;
                var newPath = change.Path;
                var host = string.IsNullOrEmpty(oldPath)
                    ? FindChangelistContaining(newPath)
                    : FindChangelistContaining(oldPath) ?? FindChangelistContaining(newPath);

                if (host == null)
                    host = _activeChangelist;

                if (!string.IsNullOrEmpty(oldPath) && !oldPath.Equals(newPath, StringComparison.Ordinal))
                {
                    foreach (var cl in Changelists)
                    {
                        if (cl.Files.Remove(oldPath))
                            dirty = true;
                    }
                }

                foreach (var cl in Changelists)
                {
                    if (!ReferenceEquals(cl, host) && cl.Files.Remove(newPath))
                        dirty = true;
                }

                if (!host.Files.Contains(newPath))
                {
                    host.Files.Add(newPath);
                    dirty = true;
                }
            }

            if (dirty)
                SaveChangelists();
        }

        private bool EnsureChangelistsValid()
        {
            var dirty = false;

            if (Changelists.Count == 0)
            {
                Changelists.Add(new Models.Changelist()
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Name = DefaultChangelistName,
                });
                dirty = true;
            }

            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var cl in Changelists)
            {
                if (MakeChangelistValid(cl, true))
                    dirty = true;

                if (!ids.Add(cl.Id))
                {
                    cl.Id = Guid.NewGuid().ToString("N");
                    ids.Add(cl.Id);
                    dirty = true;
                }
            }

            if (_activeChangelist == null || !Changelists.Contains(_activeChangelist))
            {
                _activeChangelist = Changelists.FirstOrDefault(x => x.Id.Equals(_repo.UIStates.ActiveChangelistId, StringComparison.Ordinal)) ?? Changelists[0];
                OnPropertyChanged(nameof(ActiveChangelist));
                dirty = true;
            }

            return dirty;
        }

        private static bool MakeChangelistValid(Models.Changelist cl, bool fix)
        {
            var changed = false;
            if (string.IsNullOrEmpty(cl.Id))
            {
                if (fix)
                    cl.Id = Guid.NewGuid().ToString("N");
                changed = true;
            }

            if (cl.Files == null)
            {
                if (fix)
                    cl.Files = new List<string>();
                changed = true;
            }

            if (string.IsNullOrWhiteSpace(cl.Name))
            {
                if (fix)
                    cl.Name = DefaultChangelistName;
                changed = true;
            }

            return changed;
        }

        private void SaveChangelists()
        {
            _repo.UIStates.Changelists = new List<Models.Changelist>(Changelists);
            _repo.UIStates.ActiveChangelistId = _activeChangelist?.Id ?? string.Empty;
            _repo.UIStates.Save();
        }

        private void ForgetResolvedSnapshot(Models.ConflictSnapshot snapshot)
        {
            _resolvedSnapshots.Remove(snapshot.Path);
            Commands.ConflictSnapshots.Delete(_repo.GitDir, snapshot);
            OnPropertyChanged(nameof(CanUndoMarkResolved));
        }

        private void ClearResolvedSnapshots()
        {
            if (_resolvedSnapshots.Count == 0)
                return;

            foreach (var snapshot in _resolvedSnapshots.Values)
                Commands.ConflictSnapshots.Delete(_repo.GitDir, snapshot);

            _resolvedSnapshots.Clear();
            OnPropertyChanged(nameof(CanUndoMarkResolved));
        }

        private static string DefaultChangelistName
        {
            get
            {
                var name = LocalizedText("WorkingCopy.Changelist.DefaultName");
                return string.IsNullOrWhiteSpace(name) || name.StartsWith("Text.", StringComparison.Ordinal) ? "Changes" : name;
            }
        }

        private static string NewChangelistName(int index)
        {
            var name = LocalizedText("WorkingCopy.Changelist.NewName", index);
            return string.IsNullOrWhiteSpace(name) || name.StartsWith("Text.", StringComparison.Ordinal) ? $"Changelist {index}" : name;
        }

        private static string LocalizedText(string key, params object[] args)
        {
            // WorkingCopy objects are also created off the UI thread in tests and during
            // background refreshes. Resource lookup requires the UI thread.
            return Avalonia.Threading.Dispatcher.UIThread.CheckAccess() ? App.Text(key, args) : string.Empty;
        }

        private bool IsChanged(List<Models.Change> old, List<Models.Change> cur)
        {
            if (old.Count != cur.Count)
                return true;

            for (int idx = 0; idx < old.Count; idx++)
            {
                var o = old[idx];
                var c = cur[idx];
                if (!o.Path.Equals(c.Path, StringComparison.Ordinal) ||
                    !o.OriginalPath.Equals(c.OriginalPath, StringComparison.Ordinal) ||
                    o.WorkTree != c.WorkTree ||
                    o.ConflictReason != c.ConflictReason)
                    return true;
            }

            return false;
        }

        private void UpdateDetail()
        {
            if (_selectedUnstaged is { Count: 1, HasFolder: false })
                SetDetail(_selectedUnstaged.Changes[0]);
            else
                SetDetail(null);
        }

        private void UpdateInProgressState()
        {
            var oldType = _inProgressContext != null ? _inProgressContext.GetType() : null;

            if (File.Exists(Path.Combine(_repo.GitDir, "CHERRY_PICK_HEAD")))
                InProgressContext = new CherryPickInProgress(_repo);
            else if (Directory.Exists(Path.Combine(_repo.GitDir, "rebase-merge")))
                InProgressContext = new RebaseInProgress(_repo);
            else if (Directory.Exists(Path.Combine(_repo.GitDir, "rebase-apply")) && File.Exists(Path.Combine(_repo.GitDir, "rebase-apply", "applying")))
                InProgressContext = new AmInProgress(_repo);
            else if (File.Exists(Path.Combine(_repo.GitDir, "REVERT_HEAD")))
                InProgressContext = new RevertInProgress(_repo);
            else if (File.Exists(Path.Combine(_repo.GitDir, "MERGE_HEAD")))
                InProgressContext = new MergeInProgress(_repo);
            else
                InProgressContext = null;

            if (_inProgressContext == null)
            {
                if (Directory.Exists(Path.Combine(_repo.GitDir, "rebase-apply")))
                    Directory.Delete(Path.Combine(_repo.GitDir, "rebase-apply"), true);

                if (oldType != null && IsAutoLoadedCommitMessage())
                    CommitMessage = string.Empty;
                else if (string.IsNullOrEmpty(_commitMessage))
                    LoadCommitMessageFromFile(Path.Combine(_repo.GitDir, "MERGE_MSG"));

                return;
            }

            if (_inProgressContext.GetType() == oldType && !string.IsNullOrEmpty(_commitMessage))
                return;

            if (LoadCommitMessageFromFile(Path.Combine(_repo.GitDir, "MERGE_MSG")))
                return;

            if (_inProgressContext is RebaseInProgress rebasing)
            {
                if (!LoadCommitMessageFromFile(Path.Combine(_repo.GitDir, "rebase-merge", "message")))
                {
                    var message = new Commands.QueryCommitFullMessage(_repo.FullPath, rebasing.StoppedAt?.SHA ?? "HEAD").GetResult();
                    SetAutoLoadedCommitMessage(message);
                }
            }
            else if (_inProgressContext is AmInProgress applying)
            {
                LoadCommitMessageFromFile(Path.Combine(_repo.GitDir, "rebase-apply", "final-commit"));
            }
        }

        private bool LoadCommitMessageFromFile(string file)
        {
            if (!File.Exists(file))
                return false;

            var msg = File.ReadAllText(file).Trim();
            if (string.IsNullOrEmpty(msg))
                return false;

            SetAutoLoadedCommitMessage(msg);
            return true;
        }

        private void SetAutoLoadedCommitMessage(string msg)
        {
            _autoLoadedCommitMessage = msg;
            CommitMessage = msg;
        }

        private bool IsAutoLoadedCommitMessage()
        {
            return !string.IsNullOrEmpty(_autoLoadedCommitMessage) &&
                string.Equals(_autoLoadedCommitMessage, _commitMessage, StringComparison.Ordinal);
        }

        private void SetDetail(Models.Change change)
        {
            if (_isLoadingData)
                return;

            if (change == null)
                DetailContext = null;
            else if (change.IsConflicted)
                DetailContext = new Conflict(_repo, this, change);
            else
                DetailContext = new DiffContext(_repo.FullPath, Models.DiffOption.Combined(change), _detailContext as DiffContext, this, change);
        }

        private sealed class CommitPlan
        {
            public List<Models.Change> Changes { get; } = new();
            public Dictionary<string, byte[]> PartialContents { get; } = new();
            public HashSet<string> PartialPaths { get; } = new();
            public string Error { get; set; }
        }

        private Repository _repo = null;
        private bool _isLoadingData = false;
        private bool _isCommitting = false;
        private bool _useAmend = false;
        private bool _resetAuthor = false;
        private bool _hasRemotes = false;
        private List<Models.Change> _allChanges = new List<Models.Change>();
        private List<Models.Change> _unstaged = new List<Models.Change>();
        private List<Models.Change> _visibleUnstaged = new List<Models.Change>();
        private ChangeSelection _selectedUnstaged = new(null);
        private object _detailContext = null;
        private string _filter = string.Empty;
        private string _commitMessage = string.Empty;
        private Models.Changelist _activeChangelist = null;
        private readonly Dictionary<string, bool> _checkedByPath = new Dictionary<string, bool>();

        private bool _hasUnsolvedConflicts = false;
        private InProgressContext _inProgressContext = null;
        private string _autoLoadedCommitMessage = null;
        private readonly Dictionary<string, Models.ConflictSnapshot> _resolvedSnapshots = new Dictionary<string, Models.ConflictSnapshot>();
        private readonly Dictionary<string, Models.PartialSelection> _partialSelections = new Dictionary<string, Models.PartialSelection>();
    }
}
