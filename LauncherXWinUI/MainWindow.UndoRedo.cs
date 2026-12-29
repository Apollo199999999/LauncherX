using LauncherXWinUI.Classes;
using LauncherXWinUI.Controls.GridViewItems;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WinUIEx;

namespace LauncherXWinUI
{
    /// <summary>
    /// Partial of MainWindow holding UNDO/REDO for item/tab operations (user request:
    /// undo/redo must cover every user change — add/remove items, add/remove/rename tabs,
    /// rename items, group add/remove/rename, reordering, tile size edits, dedupe/sort…).
    ///
    /// DATA-BASED SNAPSHOTS: a snapshot captures the CURRENT tab as a serialised list of
    /// {tile json, group props json, group children json} entries (captured from the LIVE
    /// controls — cheap, no UI mutation) plus the RAW FILES of every other tab copied
    /// straight from disk (no deserialisation, so icons for hidden tabs are never touched).
    /// Restore writes the entries back through UserSettingsClass and reloads the visible
    /// tab from disk. Because snapshots hold COPIES of the data (not live controls),
    /// later edits can never leak into an old snapshot.
    /// DEADLOCK NOTE: everything here is async/await — NEVER call .Result/.Wait() on
    /// LoadLauncherXItems from the UI thread (that hung the whole app on Sort).
    /// </summary>
    public sealed partial class MainWindow : WindowEx
    {
        private class TabUndoSnapshot
        {
            /// <summary>Tab index this snapshot belongs to.</summary>
            public int TabIndex;
            public List<UserSettingsClass.UndoTabEntry> Entries = new List<UserSettingsClass.UndoTabEntry>();
        }

        private class LayoutSnapshot
        {
            public int CurrentTabIndex;
            /// <summary>Serialised items of the tab that was active when the snapshot was taken.</summary>
            public List<UserSettingsClass.UndoTabEntry> CurrentTabEntries = new List<UserSettingsClass.UndoTabEntry>();
            /// <summary>Raw disk entries for every OTHER tab (copied without deserialisation).</summary>
            public List<TabUndoSnapshot> OtherTabs = new List<TabUndoSnapshot>();
            /// <summary>Copy of the tab list (for tab add/remove/rename undo).</summary>
            public List<string> Tabs = new List<string>();
        }

        private readonly Stack<LayoutSnapshot> _undoStack = new Stack<LayoutSnapshot>();
        private readonly Stack<LayoutSnapshot> _redoStack = new Stack<LayoutSnapshot>();
        private bool _restoringUndoRedo = false;
        private const int MaxUndoSnapshots = 30;

        // SNAPSHOT COALESCING: several mutation hooks can fire for ONE logical user action
        // (e.g. "add files" drops 3 tiles → each AddTileToGroup would push a snapshot).
        // Snapshots pushed within 1500ms of the previous one replace it (the newest state
        // wins; the FIRST snapshot of the burst is the one that must survive for undo).
        // A burst (explicitly opened by BeginUndoCoalescing) captures exactly ONE snapshot:
        // the first Push inside it (the pre-burst state); later pushes of the same burst are
        // skipped. Calls that do NOT open a burst always push — the old rule "skip any push
        // within 1500 ms of the previous one" merged two unrelated quick actions into one
        // undo step, and when a hook called BeginUndoCoalescing() right before its push the
        // push was skipped altogether (adding items to a group was not undoable at all).
        private bool _undoBurstOpen;
        private bool _undoBurstPushed;
        private DateTime _undoBurstAt = DateTime.MinValue;
        private const double UndoBurstWindowMs = 1500;
        // Max gap between two Begin calls of ONE loop after the burst's snapshot was taken; a
        // later push that was never announced with Begin closes the burst instead of being
        // swallowed (it used to be skipped, losing that edit's undo entry and leaving redo stale).
        private const double UndoBurstLoopWindowMs = 300;

        /// <summary>
        /// Begins a coalescing burst so every PushUndoSnapshotAsync within it collapses
        /// into the FIRST snapshot taken. Called by hooks that loop (multi-add, drag-drop
        /// of many items…). Calling it again inside a live burst keeps the burst open.
        /// </summary>
        public void BeginUndoCoalescing()
        {
            // A burst that already took its one snapshot stays open only for a SHORT window
            // (the loop keeps calling Begin before every push). After that the next Begin starts
            // a NEW burst, so a later, independent action always gets its own snapshot.
            if (_undoBurstOpen && _undoBurstPushed &&
                (DateTime.UtcNow - _undoBurstAt).TotalMilliseconds < UndoBurstLoopWindowMs) return;
            _undoBurstOpen = true;
            _undoBurstPushed = false;
            _undoBurstAt = DateTime.UtcNow;
        }

        /// <summary>
        /// True while a snapshot is being written — lets mutation hooks skip pushing
        /// snapshots for the programmatic changes made by a restore.
        /// </summary>
        public bool IsRestoringUndoRedo => _restoringUndoRedo;

        /// <summary>
        /// True when any hook must NOT push a snapshot because we are mid-restore, the
        /// initial load has not finished, or the window is closing.
        /// </summary>
        private bool CanPushUndoSnapshot()
        {
            if (_restoringUndoRedo || !_initialLoadComplete) return false;
            try
            {
                if (App.MainWindow == null) return false;
            }
            catch { return false; }
            return true;
        }

        /// <summary>
        /// Call BEFORE any operation that mutates the current tab's items, the tab list,
        /// or tab names. AWAIT this (or discard with `_ =`) — it snapshots the live grid
        /// plus the raw contents of every other tab.
        /// </summary>
        public async Task PushUndoSnapshotAsync()
        {
            try
            {
                if (!CanPushUndoSnapshot()) return;

                // COALESCING (see BeginUndoCoalescing): inside a live burst only the first
                // push is taken; that snapshot holds the state from before the whole burst.
                if (_undoBurstOpen)
                {
                    double since = (DateTime.UtcNow - _undoBurstAt).TotalMilliseconds;
                    if (!_undoBurstPushed && since < UndoBurstWindowMs)
                    {
                        _undoBurstPushed = true; // this snapshot is the state before the burst
                    }
                    else if (_undoBurstPushed && since < UndoBurstLoopWindowMs)
                    {
                        return; // same loop, one snapshot is enough
                    }
                    else
                    {
                        _undoBurstOpen = false; // stale burst: a new action pushes normally
                    }
                }

                LayoutSnapshot snap = new LayoutSnapshot
                {
                    CurrentTabIndex = UserSettingsClass.CurrentTabIndex,
                    Tabs = new List<string>(UserSettingsClass.Tabs)
                };

                // CURRENT tab: serialise the LIVE controls to the same json shape that
                // SaveLauncherXItems writes. This is a plain string copy — the snapshot can
                // never be mutated by later edits of the live controls.
                snap.CurrentTabEntries = UserSettingsClass.SerialiseItemsToUndoEntries(SerialiseGridViewItemsToList());

                // OTHER tabs: copy the raw files from disk (no deserialisation — loading the
                // live controls of every hidden tab on each mutation would be far too slow).
                for (int i = 0; i < UserSettingsClass.Tabs.Count; i++)
                {
                    if (i == UserSettingsClass.CurrentTabIndex) continue;
                    try
                    {
                        List<UserSettingsClass.UndoTabEntry> entries = await UserSettingsClass.ReadTabEntriesForUndoAsync(i);
                        snap.OtherTabs.Add(new TabUndoSnapshot { TabIndex = i, Entries = entries });
                    }
                    catch
                    {
                        snap.OtherTabs.Add(new TabUndoSnapshot { TabIndex = i, Entries = new List<UserSettingsClass.UndoTabEntry>() });
                    }
                }

                _undoStack.Push(snap);
                TrimUndoStack();
                _redoStack.Clear();
                UpdateUndoRedoMenuState();
            }
            catch { }
        }

        /// <summary>Keeps the undo stack bounded (newest MaxUndoSnapshots entries).</summary>
        private void TrimUndoStack()
        {
            while (_undoStack.Count > MaxUndoSnapshots)
            {
                // Stack.ToArray() returns entries newest-first; drop the OLDEST (last).
                LayoutSnapshot[] spare = _undoStack.ToArray();
                _undoStack.Clear();
                for (int i = Math.Min(MaxUndoSnapshots, spare.Length) - 1; i >= 0; i--)
                {
                    _undoStack.Push(spare[i]);
                }
                break;
            }
        }

        /// <summary>
        /// Serialises the CURRENT live grid into a snapshot without pushing anything —
        /// used by undo/redo to push the state being left behind onto the opposite stack.
        /// </summary>
        private async Task<LayoutSnapshot> CaptureCurrentStateAsync()
        {
            LayoutSnapshot snap = new LayoutSnapshot
            {
                CurrentTabIndex = UserSettingsClass.CurrentTabIndex,
                Tabs = new List<string>(UserSettingsClass.Tabs),
                CurrentTabEntries = UserSettingsClass.SerialiseItemsToUndoEntries(SerialiseGridViewItemsToList())
            };
            for (int i = 0; i < UserSettingsClass.Tabs.Count; i++)
            {
                if (i == UserSettingsClass.CurrentTabIndex) continue;
                try
                {
                    List<UserSettingsClass.UndoTabEntry> entries = await UserSettingsClass.ReadTabEntriesForUndoAsync(i);
                    snap.OtherTabs.Add(new TabUndoSnapshot { TabIndex = i, Entries = entries });
                }
                catch
                {
                    snap.OtherTabs.Add(new TabUndoSnapshot { TabIndex = i, Entries = new List<UserSettingsClass.UndoTabEntry>() });
                }
            }
            return snap;
        }

        /// <summary>
        /// Restores a snapshot: writes every tab's entries back to disk, rebuilds the tab
        /// strip, switches to (or reloads) the snapshot's tab, and re-hooks the linked
        /// folder watchers so linked folders keep syncing afterwards.
        /// </summary>
        private async Task RestoreSnapshotAsync(LayoutSnapshot snap)
        {
            // 1. Close any open group dialog FIRST so a stale dialog can't leak removed
            //    tiles back into the group after the restore.
            try { GridViewTileGroup.CurrentlyOpenDialog?.HideOpenDialog(); } catch { }

            // 2. Write every tab's entries back to disk.
            await UserSettingsClass.RestoreTabEntriesFromUndoAsync(snap.CurrentTabIndex, snap.CurrentTabEntries);
            foreach (TabUndoSnapshot other in snap.OtherTabs)
            {
                try { await UserSettingsClass.RestoreTabEntriesFromUndoAsync(other.TabIndex, other.Entries); } catch { }
            }

            // 3. Restore the tab list (covers tab add/remove/rename).
            UserSettingsClass.Tabs = new List<string>(snap.Tabs);
            if (snap.CurrentTabIndex < 0 || snap.CurrentTabIndex >= UserSettingsClass.Tabs.Count)
            {
                snap.CurrentTabIndex = 0;
            }
            UserSettingsClass.CurrentTabIndex = snap.CurrentTabIndex;
            UserSettingsClass.WriteSettingsFile();
            UserSettingsClass.EnsureTabDirectories();

            // 4. Rebuild the UI from the restored data.
            RebuildTabStrip();
            LoadingDialog.Visibility = Visibility.Visible;
            await Task.Delay(10);

            List<UserControl> controls = await UserSettingsClass.LoadLauncherXItems(UserSettingsClass.CurrentTabIndex);
            DeserialiseListToGridViewItems(controls);
            LayoutGroupBoxes(UserSettingsClass.GroupColumns);
            UpdateItemCounts();

            // STAGGERED ENTRANCE (beautification): the restored cards glide in.
            this.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, AnimateCardsIn);

            // 5. Re-hook the linked folder watchers for the restored items (all tabs).
            SyncLinkedFolderWatchers();

            await Task.Delay(20);
            LoadingDialog.Visibility = Visibility.Collapsed;
        }

        /// <summary>
        /// Undo: push the CURRENT state onto the redo stack, then restore the newest
        /// undo snapshot.
        /// </summary>
        private async void UndoMenuItem_Click(object sender, RoutedEventArgs e)
        {
            await UndoAsync();
        }

        /// <summary>
        /// Redo: push the CURRENT state onto the undo stack, then restore the newest
        /// redo snapshot.
        /// </summary>
        private async void RedoMenuItem_Click(object sender, RoutedEventArgs e)
        {
            await RedoAsync();
        }

        /// <summary>Enables/disables the Undo/Redo menu items to reflect the stacks.</summary>
        public void UpdateUndoRedoMenuState()
        {
            try
            {
                if (UndoMenuItem != null)
                {
                    UndoMenuItem.IsEnabled = _undoStack.Count > 0;
                }
                if (RedoMenuItem != null)
                {
                    RedoMenuItem.IsEnabled = _redoStack.Count > 0;
                }
            }
            catch { }
        }

        /// <summary>
        /// True when the user is editing text (search box, dialog text boxes…): Ctrl+Z
        /// must undo TYPING there, not the last item change.
        /// </summary>
        private bool IsTextBoxFocused()
        {
            try
            {
                Microsoft.UI.Xaml.XamlRoot root = Container?.XamlRoot;
                if (root == null) return false;
                object focused = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root);
                if (focused is TextBox) return true;
                // Also treat a focused ComboBox's editable part as text editing (defensive).
                return focused is ComboBox cb && cb.IsEditable;
            }
            catch
            {
                return false;
            }
        }

        // Debounce for held-down Ctrl+Z / Ctrl+Y repeats: one undo/redo per 300ms max.
        private DateTime _lastUndoRedoAt = DateTime.MinValue;

        /// <summary>
        /// Undo/redo entry point used by BOTH the menu items and the keyboard shortcuts:
        /// debounces key repeats and, between undo and redo, cancels each other out
        /// (redo is cleared by any new mutation anyway).
        /// PUBLIC since 1.0-bugfix: the tile/group right-click menus offer inline "Undo"
        /// toasts that need to trigger it.
        /// </summary>
        public async Task UndoAsync()
        {
            if ((DateTime.UtcNow - _lastUndoRedoAt).TotalMilliseconds < 300) return;
            _lastUndoRedoAt = DateTime.UtcNow;
            await UndoAsyncCore();
        }

        public async Task RedoAsync()
        {
            if ((DateTime.UtcNow - _lastUndoRedoAt).TotalMilliseconds < 300) return;
            _lastUndoRedoAt = DateTime.UtcNow;
            await RedoAsyncCore();
        }

        private async Task UndoAsyncCore()
        {
            try
            {
                if (_undoStack.Count == 0 || !CanPushUndoSnapshot()) return;
                _restoringUndoRedo = true;
                try
                {
                    // PEEK first, pop only after the restore succeeded: a failed restore used to
                    // consume the entry, leaving the grid half-restored and the undo lost.
                    LayoutSnapshot snap = _undoStack.Peek();
                    LayoutSnapshot current = await CaptureCurrentStateAsync();
                    await RestoreSnapshotAsync(snap);
                    _undoStack.Pop();
                    _redoStack.Push(current);
                }
                finally
                {
                    _restoringUndoRedo = false;
                    _undoBurstOpen = false;
                    _undoBurstPushed = false;
                }
                UpdateUndoRedoMenuState();
            }
            catch { try { UpdateUndoRedoMenuState(); } catch { } }
        }

        private async Task RedoAsyncCore()
        {
            try
            {
                if (_redoStack.Count == 0 || !CanPushUndoSnapshot()) return;
                _restoringUndoRedo = true;
                try
                {
                    LayoutSnapshot snap = _redoStack.Peek();
                    LayoutSnapshot current = await CaptureCurrentStateAsync();
                    await RestoreSnapshotAsync(snap);
                    _redoStack.Pop();
                    _undoStack.Push(current);
                }
                finally
                {
                    _restoringUndoRedo = false;
                    _undoBurstOpen = false;
                    _undoBurstPushed = false;
                }
                UpdateUndoRedoMenuState();
            }
            catch { try { UpdateUndoRedoMenuState(); } catch { } }
        }
    }
}
