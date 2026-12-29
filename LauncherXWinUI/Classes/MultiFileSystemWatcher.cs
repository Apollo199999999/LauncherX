using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace LauncherXWinUI.Classes
{
    /// <summary>
    /// A class that allows you to monitor multiple directories using FileSystemWatcher
    /// </summary>
    public class MultiFileSystemWatcher
    {
        /// <summary>
        /// Stores all of the paths currently being watched
        /// </summary>
        public ObservableCollection<string> WatchedPaths = new ObservableCollection<string>();

        /// <summary>
        /// Event that is raised when the contents of any of the watched directory changes
        /// </summary>
        public event EventHandler WatchedChanged = delegate { };

        /// <summary>
        /// Stores all the FileSystemWatchers created to watch each directory
        /// </summary>
        private List<FileSystemWatcher> FileSystemWatchers = new List<FileSystemWatcher>();

        public MultiFileSystemWatcher() 
        {
            // Monitor when the WatchedPaths changes
            WatchedPaths.CollectionChanged += WatchedPaths_CollectionChanged;
        }

        public void Dispose()
        {
            // Dispose of all existing FileSystemWatchers, then forget them so they are never
            // double-disposed by a later rebuild or a second Dispose call.
            DisposeAllWatchers();
        }

        private void DisposeAllWatchers()
        {
            foreach (FileSystemWatcher watcher in FileSystemWatchers)
            {
                try
                {
                    watcher.EnableRaisingEvents = false;
                }
                catch { }
                watcher.Dispose();
            }
            FileSystemWatchers.Clear();
        }

        private void WatchedPaths_CollectionChanged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            // Tear down all existing watchers first (the old code disposed them but left the
            // dead instances in the list — leaking entries and double-disposing them later).
            DisposeAllWatchers();

            // Re-initialise FileSystemWatchers for all of the WatchedPaths
            foreach (string watchedPath in WatchedPaths)
            {
                try
                {
                    // A linked folder may have been deleted/renamed externally or hold an
                    // otherwise invalid path; constructing/enabling a watcher for it used to
                    // throw straight onto the UI thread and crash the app.
                    if (string.IsNullOrWhiteSpace(watchedPath) || !Directory.Exists(watchedPath))
                    {
                        continue;
                    }

                    FileSystemWatcher fileSystemWatcher = new FileSystemWatcher(watchedPath);
                    fileSystemWatcher.NotifyFilter = NotifyFilters.Attributes
                                     | NotifyFilters.CreationTime
                                     | NotifyFilters.DirectoryName
                                     | NotifyFilters.FileName
                                     | NotifyFilters.LastAccess
                                     | NotifyFilters.LastWrite
                                     | NotifyFilters.Security
                                     | NotifyFilters.Size;
                    fileSystemWatcher.EnableRaisingEvents = true;
                    fileSystemWatcher.Changed += FileSystemWatcher_Changed;
                    fileSystemWatcher.Created += FileSystemWatcher_Changed;
                    fileSystemWatcher.Deleted += FileSystemWatcher_Changed;
                    fileSystemWatcher.Renamed += FileSystemWatcher_Changed;
                    // Swallow internal buffer overflows instead of letting the exception tear
                    // down the process from a thread-pool thread.
                    fileSystemWatcher.Error += FileSystemWatcher_Error;
                    FileSystemWatchers.Add(fileSystemWatcher);
                }
                catch
                {
                    // Skip paths we cannot watch; syncing will simply resume when the folder
                    // exists again and WatchedPaths is next rebuilt.
                }
            }
        }

        private void FileSystemWatcher_Error(object sender, ErrorEventArgs e)
        {
            // An unhandled Error event lets InternalBufferOverflowException escape on a
            // background thread and crash the whole app. Ignore and keep going.
        }

        private void FileSystemWatcher_Changed(object sender, FileSystemEventArgs e)
        {
            // Raise an event
            WatchedChanged(sender, e);
        }
    }
}
