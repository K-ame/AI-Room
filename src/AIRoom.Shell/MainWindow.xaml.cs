using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AIRoom.Packaging;
using AIRoom.Settings;
using AIRoom.Shell.Data;
using AIRoom.Shell.Editor;
using AIRoom.Shell.Localization;
using AIRoom.Shell.Playback;
using Microsoft.Win32;
using IOPath = System.IO.Path;

namespace AIRoom.Shell
{
    public partial class MainWindow : Window
    {
        private readonly AppPaths _paths;
        private readonly AppSettings _settings;
        private readonly UsageStore _usage;
        private readonly LibraryService _library;
        private readonly ProjectService _projects;
        private readonly List<LibraryItem> _libraryItems = new List<LibraryItem>();
        private readonly List<ProjectItem> _projectItems = new List<ProjectItem>();
        private readonly ObservableCollection<LibraryItem> _recentItems = new ObservableCollection<LibraryItem>();
        private readonly ListCollectionView _libraryView;
        private readonly ListCollectionView _projectView;

        private static string T(string key)
        {
            return LocalizationManager.Instance.Get(key);
        }

        private static string TF(string key, params (string Name, object Value)[] values)
        {
            return LocalizationManager.Instance.Format(key, values);
        }

        private static string TFC(string key, int count, params (string Name, object Value)[] values)
        {
            return LocalizationManager.Instance.FormatCount(key, count, values);
        }

        private readonly List<Action> _roomRefreshActions = new List<Action>();
        private readonly DispatcherTimer _toastTimer;

        private bool _initialized;
        private bool _settingsLoading;
        private bool _updatingFilters;
        private DispatcherTimer _searchDebounce;
        private bool _suppressSelectionSync;
        private bool _suppressSettingsTab;
        private bool _generatingRoomSettings;
        private bool _gridMode = true;
        private LibraryItem _heroItem;
        private string _selectedRoomId;
        private string _selectedProjectPath;
        private string _playbackSurface;
        private bool _showCover = true;
        private object _selectedItem;
        private string _settingsTab = "common";
        private Action _dialogPrimaryAction;
        private PlaybackSession _playback;
        private WindowState _windowStateBeforePlayback = WindowState.Normal;

        public MainWindow(AppPaths paths, AppSettings settings)
        {
            _paths = paths ?? throw new ArgumentNullException(nameof(paths));
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _usage = new UsageStore(_paths);
            _usage.Load();

            InitializeComponent();

            _library = new LibraryService(_paths, _usage);
            _projects = new ProjectService(_paths, _usage);

            _libraryView = new ListCollectionView(_libraryItems) { Filter = FilterLibrary };
            _projectView = new ListCollectionView(_projectItems) { Filter = FilterProject };

            LibraryGrid.ItemsSource = _libraryView;
            LibraryList.ItemsSource = _libraryView;
            RecentList.ItemsSource = _recentItems;
            ProjectsList.ItemsSource = _projectView;

            // A collection view has a current item; without this the list boxes would
            // select the first row on every refresh and race the details pane.
            LibraryGrid.IsSynchronizedWithCurrentItem = false;
            LibraryList.IsSynchronizedWithCurrentItem = false;
            RecentList.IsSynchronizedWithCurrentItem = false;
            ProjectsList.IsSynchronizedWithCurrentItem = false;

            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.8) };
            _toastTimer.Tick += ToastTimer_Tick;

            AboutDataPath.Text = _paths.Root;

            _updatingFilters = true;
            SortBox.SelectedIndex = 0;
            _updatingFilters = false;

            ApplySort();
            UpdateViewModeButtons();
            Closing += MainWindow_Closing;
        }

        private void MainWindow_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_playback != null)
            {
                _playback.Dispose();
                _playback = null;
            }
        }

        // =====================================================================
        //  startup
        // =====================================================================

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            if (_initialized) return;
            _initialized = true;

            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                bool seeded = _library.SeedIfNeeded();

                ReloadProjects(false);
                ReloadLibrary(true);
                LoadSettingsControls();
                ApplyUiScale();

                // settings.md section 4: last_project / last_room fall back to home when the target
                // no longer exists. Projects are already sorted by last edit; rooms by last played.
                string startPage = _settings.Common.StartPage;
                if (startPage == "last_project" && _projectItems.Count > 0)
                {
                    NavProjects.IsChecked = true;
                    ShowProjects();
                    SelectProjectItem(_projectItems[0], true);
                }
                else if (startPage == "last_room" && _libraryItems.Any(item => item.LastPlayed.HasValue))
                {
                    var lastRoom = _libraryItems
                        .Where(item => item.LastPlayed.HasValue)
                        .OrderByDescending(item => item.LastPlayed.Value)
                        .First();
                    NavHome.IsChecked = true;
                    ShowHome(true);
                    SelectLibraryItem(lastRoom, true);
                }
                else
                {
                    NavHome.IsChecked = true;
                    ShowHome(false);
                }

                if (seeded) ShowToast(TF("toast.seedAdded", ("title", "小工作室")));
                else if (!string.IsNullOrEmpty(_library.LastSeedError))
                    ShowToast(T("toast.seedFailed"));
            }
            catch (Exception ex)
            {
                ShellLog.Error("Could not initialise the shell", ex);
                ShowMessage(T("dialog.startupProblem"), ex.Message, ex.ToString());
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        private void ReloadLibrary(bool selectFirst)
        {
            string selectedId = (_selectedItem as LibraryItem)?.Id;
            IReadOnlyList<LibraryItem> loaded;
            try
            {
                loaded = _library.Load();
            }
            catch (Exception ex)
            {
                ShellLog.Error("Could not load the library", ex);
                loaded = new List<LibraryItem>();
            }

            _suppressSelectionSync = true;
            try
            {
                _libraryItems.Clear();
                _libraryItems.AddRange(loaded);
                RebuildTagFilter();
                ApplySort();
                RebuildRecent();
                UpdateLibraryVisibility();
                UpdateHomeChrome();
            }
            finally
            {
                _suppressSelectionSync = false;
            }

            LibraryItem match = null;
            if (!string.IsNullOrEmpty(selectedId))
                match = _libraryItems.FirstOrDefault(item => string.Equals(item.Id, selectedId, StringComparison.Ordinal));

            if (match != null && _libraryView.Contains(match))
            {
                SelectLibraryItem(match, true);
            }
            else if (_selectedItem is LibraryItem)
            {
                ClearSelection();
            }
            else if (selectFirst && _libraryItems.Count > 0 && NavProjects.IsChecked != true)
            {
                SelectLibraryItem(_libraryItems[0], true);
            }
        }

        private void ReloadProjects(bool selectFirst)
        {
            string selectedPath = (_selectedItem as ProjectItem)?.Path;
            IReadOnlyList<ProjectItem> loaded;
            try
            {
                loaded = _projects.Load();
            }
            catch (Exception ex)
            {
                ShellLog.Error("Could not load projects", ex);
                loaded = new List<ProjectItem>();
            }

            _suppressSelectionSync = true;
            try
            {
                _projectItems.Clear();
                _projectItems.AddRange(loaded);
                _projectView.Refresh();
            }
            finally
            {
                _suppressSelectionSync = false;
            }

            ProjectCountText.Text = _projectItems.Count.ToString(CultureInfo.InvariantCulture);
            int shown = _projectView.Cast<object>().Count();
            ProjectsList.Visibility = shown > 0 ? Visibility.Visible : Visibility.Collapsed;
            ProjectsEmpty.Visibility = shown == 0 ? Visibility.Visible : Visibility.Collapsed;

            ProjectItem match = null;
            if (!string.IsNullOrEmpty(selectedPath))
                match = _projectItems.FirstOrDefault(item => string.Equals(item.Path, selectedPath, StringComparison.OrdinalIgnoreCase));
            if (match != null && _projectView.Contains(match))
                SelectProjectItem(match, true);
            else if (selectFirst && _projectItems.Count > 0)
                SelectProjectItem(_projectItems[0], true);

            UpdateDetailsChrome();
        }

        private void RebuildRecent()
        {
            _suppressSelectionSync = true;
            try
            {
                _recentItems.Clear();
                foreach (var item in _libraryItems
                             .Where(item => item.LastPlayed.HasValue)
                             .OrderByDescending(item => item.LastPlayed)
                             .ThenBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase)
                             .Take(8))
                    _recentItems.Add(item);
            }
            finally
            {
                _suppressSelectionSync = false;
            }

            _heroItem = _libraryItems.FirstOrDefault(x => x.Id == _selectedRoomId);
        }

        private void UpdateHomeChrome()
        {
            bool filtered = HasActiveFilter;
            UpdateCover();
            RecentSection.Visibility = _recentItems.Count > 1 && !filtered ? Visibility.Visible : Visibility.Collapsed;
            FirstRunCard.Visibility = _libraryItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateDetailsChrome();
        }

        private void UpdateDetailsChrome()
        {
            bool firstRun = _libraryItems.Count == 0 && _projectItems.Count == 0;
            DetailsPanel.Visibility = firstRun ? Visibility.Collapsed : Visibility.Visible;
            DetailsColumn.Width = firstRun ? new GridLength(0) : new GridLength(350);
        }

        private void UpdateLibraryVisibility()
        {
            LibrarySection.Visibility = _libraryItems.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            int shown = _libraryView.Cast<object>().Count();
            LibraryHeaderCount.Text = TFC("filter.countRooms", shown, ("count", shown));
            LibraryCountText.Text = _libraryItems.Count.ToString(CultureInfo.InvariantCulture);
            LibraryGrid.Visibility = shown > 0 && _gridMode ? Visibility.Visible : Visibility.Collapsed;
            LibraryList.Visibility = shown > 0 && !_gridMode ? Visibility.Visible : Visibility.Collapsed;
            LibraryEmpty.Visibility = shown == 0 && _libraryItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // =====================================================================
        //  filtering / sorting
        // =====================================================================

        private bool FilterLibrary(object value)
        {
            var item = value as LibraryItem;
            if (item == null) return false;

            string query = SearchBox == null ? string.Empty : (SearchBox.Text ?? string.Empty).Trim();
            if (query.Length > 0 &&
                !Contains(item.Title, query) &&
                !Contains(item.Author, query) &&
                !Contains(item.Description, query) &&
                !Contains(item.Id, query) &&
                !(item.Tags != null && item.Tags.Any(tag => Contains(tag, query))))
                return false;

            string tag = TagFilter == null ? null : TagFilter.SelectedValue as string;
            if (!string.IsNullOrEmpty(tag) && tag != "*" &&
                (item.Tags == null || !item.Tags.Contains(tag, StringComparer.CurrentCultureIgnoreCase)))
                return false;

            string kind = TypeFilter == null ? null : TypeFilter.SelectedValue as string;
            if (!string.IsNullOrEmpty(kind) && kind != "*" &&
                !string.Equals(item.Kind, kind, StringComparison.Ordinal))
                return false;

            return true;
        }

        private bool FilterProject(object value)
        {
            var item = value as ProjectItem;
            if (item == null) return false;

            string query = SearchBox == null ? string.Empty : (SearchBox.Text ?? string.Empty).Trim();
            if (query.Length == 0) return true;
            return Contains(item.Title, query) ||
                   Contains(item.Author, query) ||
                   Contains(item.Description, query) ||
                   Contains(item.Path, query) ||
                   (item.Tags != null && item.Tags.Any(tag => Contains(tag, query)));
        }

        private static bool Contains(string value, string query)
        {
            return !string.IsNullOrEmpty(value) && value.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0;
        }

        private bool HasActiveFilter
        {
            get
            {
                string query = SearchBox == null ? string.Empty : (SearchBox.Text ?? string.Empty).Trim();
                string tag = TagFilter == null ? null : TagFilter.SelectedValue as string;
                string kind = TypeFilter == null ? null : TypeFilter.SelectedValue as string;
                return query.Length > 0 ||
                       (!string.IsNullOrEmpty(tag) && tag != "*") ||
                       (!string.IsNullOrEmpty(kind) && kind != "*");
            }
        }

        private void ApplySort()
        {
            string mode = SortBox == null ? "recent" : SortBox.SelectedValue as string;
            _libraryView.CustomSort = new LibraryComparer(string.IsNullOrEmpty(mode) ? "recent" : mode);
            _libraryView.Refresh();
        }

        private void RebuildTagFilter()
        {
            if (TagFilter == null) return;
            _updatingFilters = true;
            try
            {
                string current = TagFilter.SelectedValue as string ?? "*";
                TagFilter.Items.Clear();
                TagFilter.Items.Add(new ComboBoxItem
                {
                    Content = LocalizationManager.Instance.Get("filter.allTags"),
                    Tag = "*"
                });
                foreach (string tag in _libraryItems
                             .Where(item => item.Tags != null)
                             .SelectMany(item => item.Tags)
                             .Where(tag => !string.IsNullOrWhiteSpace(tag))
                             .Distinct(StringComparer.CurrentCultureIgnoreCase)
                             .OrderBy(tag => tag, StringComparer.CurrentCultureIgnoreCase))
                {
                    TagFilter.Items.Add(new ComboBoxItem { Content = tag, Tag = tag });
                }

                bool found = false;
                foreach (ComboBoxItem item in TagFilter.Items)
                {
                    if (string.Equals(item.Tag as string, current, StringComparison.CurrentCultureIgnoreCase))
                    {
                        TagFilter.SelectedItem = item;
                        found = true;
                        break;
                    }
                }
                if (!found) TagFilter.SelectedIndex = 0;
            }
            finally
            {
                _updatingFilters = false;
            }
        }

        private void RefreshFilteredViews()
        {
            _suppressSelectionSync = true;
            try
            {
                _libraryView.Refresh();
                _projectView.Refresh();
            }
            finally
            {
                _suppressSelectionSync = false;
            }

            RestoreVisibleSelection();

            UpdateLibraryVisibility();
            UpdateHomeChrome();
            int shown = _projectView.Cast<object>().Count();
            ProjectsList.Visibility = shown > 0 ? Visibility.Visible : Visibility.Collapsed;
            ProjectsEmpty.Visibility = shown == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (SearchBox == null) return;
            SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;
            ClearSearchButton.Visibility = string.IsNullOrEmpty(SearchBox.Text)
                ? Visibility.Collapsed
                : Visibility.Visible;
            if (!_initialized) return;

            if (_searchDebounce == null)
            {
                _searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
                _searchDebounce.Tick += (_, __) =>
                {
                    _searchDebounce.Stop();
                    RefreshFilteredViews();
                };
            }
            _searchDebounce.Stop();
            _searchDebounce.Start();
        }

        private void ClearSearch_Click(object sender, RoutedEventArgs e)
        {
            if (_searchDebounce != null) _searchDebounce.Stop();
            SearchBox.Clear();
            _updatingFilters = true;
            try
            {
                if (TagFilter != null) TagFilter.SelectedIndex = 0;
                if (TypeFilter != null) TypeFilter.SelectedIndex = 0;
            }
            finally
            {
                _updatingFilters = false;
            }
            RefreshFilteredViews();
            EnsureSelection();
            SearchBox.Focus();
        }

        private void EnsureSelection()
        {
            if (_selectedItem != null) return;
            if (HomeView.Visibility == Visibility.Visible)
            {
                if (_libraryView.Cast<object>().FirstOrDefault() is LibraryItem libraryItem)
                {
                    SelectLibraryItem(libraryItem, true);
                    return;
                }
            }
            if (ProjectsView.Visibility == Visibility.Visible &&
                _projectView.Cast<object>().FirstOrDefault() is ProjectItem projectItem)
            {
                SelectProjectItem(projectItem, true);
            }
        }

        private void TagFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_initialized || _updatingFilters) return;
            RefreshFilteredViews();
        }

        private void TypeFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_initialized || _updatingFilters) return;
            RefreshFilteredViews();
        }

        private void Sort_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_initialized || _updatingFilters) return;
            _suppressSelectionSync = true;
            try { ApplySort(); }
            finally { _suppressSelectionSync = false; }

            if (_selectedItem is LibraryItem libraryItem)
            {
                if (_libraryView.Contains(libraryItem)) SelectLibraryItem(libraryItem, true);
                else ClearSelection();
            }
            UpdateLibraryVisibility();
        }

        private void ViewMode_Click(object sender, RoutedEventArgs e)
        {
            string mode = (sender as FrameworkElement)?.Tag as string;
            _gridMode = !string.Equals(mode, "list", StringComparison.Ordinal);
            UpdateViewModeButtons();
            UpdateLibraryVisibility();
            if (_selectedItem is LibraryItem libraryItem) SelectLibraryItem(libraryItem, true);
        }

        private void UpdateViewModeButtons()
        {
            GridModeButton.SetResourceReference(ForegroundProperty, _gridMode ? "AccentBrush" : "MutedBrush");
            ListModeButton.SetResourceReference(ForegroundProperty, _gridMode ? "MutedBrush" : "AccentBrush");
        }

        // =====================================================================
        //  selection / details
        // =====================================================================

        private void LibraryGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_initialized || _suppressSelectionSync) return;
            if (LibraryGrid.SelectedItem is LibraryItem item)
            {
                SelectLibraryItem(item, true);
                return;
            }
            if (LibraryList.SelectedItem == null && !(ProjectsList.SelectedItem is ProjectItem))
                ClearSelection();
        }

        private void LibraryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_initialized || _suppressSelectionSync) return;
            if (LibraryList.SelectedItem is LibraryItem item)
            {
                SelectLibraryItem(item, true);
                return;
            }
            if (LibraryGrid.SelectedItem == null && !(ProjectsList.SelectedItem is ProjectItem))
                ClearSelection();
        }

        private void RecentList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_initialized || _suppressSelectionSync) return;
            if (RecentList.SelectedItem is LibraryItem item)
                SelectLibraryItem(item, true);
        }

        private void ProjectsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_initialized || _suppressSelectionSync) return;
            if (ProjectsList.SelectedItem is ProjectItem item)
                SelectProjectItem(item, true);
            else if (LibraryGrid.SelectedItem == null && LibraryList.SelectedItem == null)
                ClearSelection();
        }

        private void SelectLibraryItem(LibraryItem item, bool syncLists)
        {
            if (item == null) return;
            _selectedItem = item;
            _selectedRoomId = item.Id;
            _heroItem = item;
            UpdateCover();
            LibraryDetails.DataContext = item;
            ProjectDetails.DataContext = null;
            DetailsEmpty.Visibility = Visibility.Collapsed;
            LibraryDetails.Visibility = Visibility.Visible;
            ProjectDetails.Visibility = Visibility.Collapsed;

            if (!syncLists) return;
            _suppressSelectionSync = true;
            try
            {
                if (_libraryView.Contains(item))
                {
                    if (!ReferenceEquals(LibraryGrid.SelectedItem, item)) LibraryGrid.SelectedItem = item;
                    if (!ReferenceEquals(LibraryList.SelectedItem, item)) LibraryList.SelectedItem = item;
                }
                if (ProjectsList.SelectedItem != null) ProjectsList.SelectedItem = null;
                if (_recentItems.Contains(item) && !ReferenceEquals(RecentList.SelectedItem, item))
                    RecentList.SelectedItem = item;
            }
            finally
            {
                _suppressSelectionSync = false;
            }
        }

        private void SelectProjectItem(ProjectItem item, bool syncLists)
        {
            if (item == null) return;
            _selectedItem = item;
            _selectedProjectPath = item.Path;
            ProjectDetails.DataContext = item;
            LibraryDetails.DataContext = null;
            DetailsEmpty.Visibility = Visibility.Collapsed;
            LibraryDetails.Visibility = Visibility.Collapsed;
            ProjectDetails.Visibility = Visibility.Visible;

            if (!syncLists) return;
            _suppressSelectionSync = true;
            try
            {
                if (_projectView.Contains(item) && !ReferenceEquals(ProjectsList.SelectedItem, item))
                    ProjectsList.SelectedItem = item;
                if (LibraryGrid.SelectedItem != null) LibraryGrid.SelectedItem = null;
                if (LibraryList.SelectedItem != null) LibraryList.SelectedItem = null;
                if (RecentList.SelectedItem != null) RecentList.SelectedItem = null;
            }
            finally
            {
                _suppressSelectionSync = false;
            }
        }

        private void ClearSelection()
        {
            _selectedItem = null;
            _heroItem = null;
            UpdateCover();
            LibraryDetails.DataContext = null;
            ProjectDetails.DataContext = null;
            LibraryDetails.Visibility = Visibility.Collapsed;
            ProjectDetails.Visibility = Visibility.Collapsed;
            DetailsEmpty.Visibility = Visibility.Visible;

            _suppressSelectionSync = true;
            try
            {
                LibraryGrid.SelectedItem = null;
                LibraryList.SelectedItem = null;
                ProjectsList.SelectedItem = null;
                RecentList.SelectedItem = null;
            }
            finally
            {
                _suppressSelectionSync = false;
            }
        }

        // =====================================================================
        //  navigation
        // =====================================================================

        private void Nav_Checked(object sender, RoutedEventArgs e)
        {
            if (!_initialized) return;
            string tag = (sender as FrameworkElement)?.Tag as string;
            if (tag == "projects") ShowProjects();
            else ShowHome(false);
        }

        private void ShowHome(bool scrollToLibrary)
        {
            HomeView.Visibility = Visibility.Visible;
            ProjectsView.Visibility = Visibility.Collapsed;
            UpdateLibraryVisibility();
            RestoreVisibleSelection();
            if (scrollToLibrary)
                Dispatcher.BeginInvoke(new Action(() => LibrarySection.BringIntoView()), DispatcherPriority.Background);
            else
                StageScroll.ScrollToTop();
        }

        private void ShowProjects()
        {
            HomeView.Visibility = Visibility.Collapsed;
            ProjectsView.Visibility = Visibility.Visible;
            UpdateLibraryVisibility();
            int shown = _projectView.Cast<object>().Count();
            ProjectsList.Visibility = shown > 0 ? Visibility.Visible : Visibility.Collapsed;
            ProjectsEmpty.Visibility = shown == 0 ? Visibility.Visible : Visibility.Collapsed;
            StageScroll.ScrollToTop();

            RestoreVisibleSelection();
        }

        private void RestoreVisibleSelection()
        {
            if (NavProjects.IsChecked != true)
            {
                var rooms = _libraryView.Cast<LibraryItem>();
                var room = rooms.FirstOrDefault(x => x.Id == _selectedRoomId) ?? rooms.FirstOrDefault();
                if (room != null) SelectLibraryItem(room, true);
                else ClearSelection();
                return;
            }
            var visible = _projectView.Cast<ProjectItem>();
            var project = visible.FirstOrDefault(p => p.Path == _selectedProjectPath) ?? visible.FirstOrDefault();
            if (project != null) SelectProjectItem(project, true);
            else ClearSelection();
        }

        // =====================================================================
        //  play / edit / import / uninstall
        // =====================================================================

        private void Play(LibraryItem item)
        {
            if (item == null) return;
            if (_playback != null)
            {
                ShowToast(T("toast.playerRunning"));
                return;
            }

            _usage.MarkPlayed(item.Id);
            ReloadLibrary(false);
            LibraryItem current = _libraryItems.FirstOrDefault(candidate => string.Equals(candidate.Id, item.Id, StringComparison.Ordinal));
            if (current != null) SelectLibraryItem(current, true);

            PlaybackSession session = null;
            try
            {
                session = PlaybackLauncher.Launch(
                    item,
                    _paths,
                    _settings,
                    message =>
                    {
                        if (!ReferenceEquals(_playback, session)) return;
                        _playback = null;
                        if (session != null) session.Dispose();
                        ApplyPlayerSettings();
                        if (WindowState == WindowState.Minimized)
                            WindowState = _windowStateBeforePlayback;
                        ShowDialogInternal(TF("dialog.playbackFailed", ("title", item.Title)), message, T("dialog.close"), null, null, null);
                    },
                    () =>
                    {
                        if (!ReferenceEquals(_playback, session)) return;
                        _windowStateBeforePlayback = WindowState;
                        WindowState = WindowState.Minimized;
                    },
                    () =>
                    {
                        if (!ReferenceEquals(_playback, session)) return;
                        _playback = null;
                        if (session != null) session.Dispose();
                        WindowState = _windowStateBeforePlayback;
                        ApplyPlayerSettings();
                        Activate();
                        ShowToast(T("toast.returned"));
                    }, _playbackSurface);
                _playback = session;
                ShowToast(T("toast.launchingPlayer"));
            }
            catch (Exception ex)
            {
                if (session != null) session.Dispose();
                ShowDialogInternal(TF("dialog.playbackFailed", ("title", item.Title)), ex.Message, T("dialog.close"), null, null, null);
            }
        }

        private void Edit(LibraryItem item)
        {
            if (item == null) return;
            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                ProjectItem project = _projects.CreateEditableCopy(item);
                ReloadProjects(false);
                NavProjects.IsChecked = true;
                ShowProjects();
                SelectProjectItem(project, true);
                ShowToast(T("toast.projectCopyCreated"));
                // editor-ui.md section 2: editing a package copies it into a project and enters the Editor.
                // The editor runs its own modal loop, so drop the wait cursor before handing over.
                Mouse.OverrideCursor = null;
                OpenProject(project);
            }
            catch (Exception ex)
            {
                ShellLog.Error("Could not create an editable copy", ex);
                ShowMessage(T("dialog.copyFailed"), ex.Message);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        private void Import_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = T("dialog.importTitle"),
                Filter = T("dialog.importFilter"),
                CheckFileExists = true,
                Multiselect = false
            };
            if (dialog.ShowDialog(this) != true) return;
            ImportPackage(dialog.FileName);
        }

        private void ImportPackage(string path)
        {
            InstallPackage(path, false);
        }

        private void InstallPackage(string path, bool replace)
        {
            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                LibraryEntry entry = _library.Install(path, replace);
                ReloadLibrary(false);
                LibraryItem item = _libraryItems.FirstOrDefault(candidate => string.Equals(candidate.Id, entry.Id, StringComparison.Ordinal));
                if (item != null) SelectLibraryItem(item, true);
                ShowToast(TF(replace ? "toast.replaced" : "toast.imported", ("title", item == null ? entry.Title : item.Title)));
            }
            catch (PackageException ex) when (!replace && string.Equals(ex.Code, "already_installed", StringComparison.Ordinal))
            {
                // editor-ui.md section 3.12: the same id + version is never overwritten silently.
                ShowDialogInternal(
                    T("dialog.importDuplicateTitle"),
                    T("dialog.importDuplicateBody"),
                    T("dialog.replace"),
                    () => InstallPackage(path, true),
                    T("dialog.cancel"),
                    null);
            }
            catch (PackageException ex)
            {
                ShellLog.Error("Could not import package", ex);
                string details = ex.Issues == null || ex.Issues.Count == 0
                    ? null
                    : string.Join(Environment.NewLine, ex.Issues.Select(IssueText.Package));
                ShowMessage(T("dialog.importFailed"),
                    details == null ? ex.Message : T("dialog.importInvalidBody"), details);
            }
            catch (Exception ex)
            {
                ShellLog.Error("Could not import package", ex);
                ShowMessage(T("dialog.importFailed"), ex.Message, ex.ToString());
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        private void Window_PreviewDragOver(object sender, DragEventArgs e)
        {
            var paths = e.Data.GetDataPresent(DataFormats.FileDrop)
                ? e.Data.GetData(DataFormats.FileDrop) as string[]
                : null;
            bool hasPackage = paths != null &&
                              paths.Any(path => path.EndsWith(".airoom", StringComparison.OrdinalIgnoreCase));
            e.Effects = hasPackage ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void Window_PreviewDrop(object sender, DragEventArgs e)
        {
            var paths = e.Data.GetDataPresent(DataFormats.FileDrop)
                ? e.Data.GetData(DataFormats.FileDrop) as string[]
                : null;
            string package = paths?.FirstOrDefault(path => path.EndsWith(".airoom", StringComparison.OrdinalIgnoreCase));
            if (package == null)
            {
                ShowToast(T("toast.importOnlyPackage"));
                return;
            }
            ImportPackage(package);
        }

        private void DetailsUninstall_Click(object sender, RoutedEventArgs e)
        {
            var item = _selectedItem as LibraryItem;
            if (item == null) return;
            // editor-ui.md section 3.12: the installed files are in use while the player runs.
            if (_playback != null)
            {
                ShowToast(T("toast.uninstallWhilePlaying"));
                return;
            }
            ShowDialogInternal(
                TF("dialog.uninstallTitle", ("title", item.Title)),
                T("dialog.uninstallBody"),
                T("dialog.uninstall"),
                () =>
                {
                    try
                    {
                        _library.Uninstall(item);
                        ReloadLibrary(false);
                        ClearSelection();
                        ShowToast(TF("toast.uninstalled", ("title", item.Title)));
                    }
                    catch (Exception ex)
                    {
                        ShellLog.Error("Could not uninstall package", ex);
                        ShowMessage(T("dialog.uninstallFailed"), ex.Message);
                    }
                },
                T("dialog.cancel"),
                null);
        }

        private void DetailsPlay_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedItem is LibraryItem item) Play(item);
        }

        private void DetailsEdit_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedItem is LibraryItem item) Edit(item);
        }

        private void HeroPlay_Click(object sender, RoutedEventArgs e)
        {
            Play(_heroItem);
        }

        private void CardPlay_Click(object sender, RoutedEventArgs e)
        {
            var item = (sender as FrameworkElement)?.DataContext as LibraryItem;
            if (item != null) Play(item);
            e.Handled = true;
        }

        private void LibraryGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (LibraryGrid.SelectedItem is LibraryItem item) Play(item);
        }

        private void LibraryList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (LibraryList.SelectedItem is LibraryItem item) Play(item);
        }

        private void RecentList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (RecentList.SelectedItem is LibraryItem item) Play(item);
        }

        private void ProjectsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (ProjectsList.SelectedItem is ProjectItem item) OpenProject(item);
        }

        private void ProjectEdit_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedItem is ProjectItem item) OpenProject(item);
        }

        private void ProjectReveal_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedItem is ProjectItem item) OpenFolder(item.Path);
        }

        private void OpenProject(ProjectItem item)
        {
            if (item == null || string.IsNullOrEmpty(item.Path)) return;

            EditorWindow editor = null;
            string languageBefore = LocalizationManager.Instance.Language;
            try
            {
                var overlay = ProjectSettingsStore.Load(item.Path);
                foreach (var issue in overlay.Issues)
                    ShellLog.Info("project settings: " + issue);
                var editorSettings = EditorSettings.Resolve(_settings.Editor, overlay.Overlay);

                editor = new EditorWindow(item.Path, _settings, editorSettings, _paths);
                editor.Owner = this;
                Hide();
                editor.ShowDialog();
            }
            catch (Exception ex)
            {
                ShellLog.Error("Could not open editor for " + item.Path, ex);
                ShowMessage(T("dialog.openEditorFailed"), ex.Message);
            }
            finally
            {
                if (editor != null)
                {
                    _projects.MarkEdited(item);
                    ReloadProjects(false);
                }
                // The editor shares the live AppSettings instance, so common changes made there
                // (theme, scale, language, reduced motion) must be reflected on the way back.
                ThemeManager.Apply(_settings.Common.Theme);
                ApplyUiScale();
                if (!string.Equals(languageBefore, LocalizationManager.Instance.Language, StringComparison.Ordinal))
                {
                    ReloadLibrary(false);
                    ReloadProjects(false);
                    UpdateViewModeButtons();
                }
                Show();
                Activate();
            }
        }

        private void DetailsReveal_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedItem is LibraryItem item) OpenFolder(item.PackagePath);
        }

        private void DetailsRoomSettings_Click(object sender, RoutedEventArgs e)
        {
            OpenSettings("room");
        }

        private void OpenProjectsFolder_Click(object sender, RoutedEventArgs e)
        {
            Directory.CreateDirectory(_paths.ProjectsRoot);
            OpenFolder(_paths.ProjectsRoot);
        }

        private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
        {
            _paths.Ensure();
            OpenFolder(_paths.Root);
        }

        private void OpenFolder(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                ShellLog.Error("Could not open folder " + path, ex);
                ShowMessage(T("dialog.openFolderFailed"), ex.Message);
            }
        }

        // =====================================================================
        //  new project
        // =====================================================================

        private void NewProject_Click(object sender, RoutedEventArgs e)
        {
            NewProjectNameBox.Text = T("dialog.defaultProjectName");
            NewProjectOverlay.Visibility = Visibility.Visible;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                NewProjectNameBox.Focus();
                NewProjectNameBox.SelectAll();
            }), DispatcherPriority.Background);
        }

        private void NewProjectConfirm_Click(object sender, RoutedEventArgs e)
        {
            string name = NewProjectNameBox.Text;
            NewProjectOverlay.Visibility = Visibility.Collapsed;
            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                ProjectItem created = _projects.CreateProject(name, NewEmpty.IsChecked == true);
                ReloadProjects(false);
                NavProjects.IsChecked = true;
                ShowProjects();
                SelectProjectItem(created, true);
                Mouse.OverrideCursor = null;
                OpenProject(created);
            }
            catch (Exception ex)
            {
                ShellLog.Error("Could not create project", ex);
                ShowMessage(T("dialog.createProjectFailed"), ex.Message);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        private void NewProjectCancel_Click(object sender, RoutedEventArgs e)
        {
            NewProjectOverlay.Visibility = Visibility.Collapsed;
        }

        private void NewProjectBackdrop_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (ReferenceEquals(e.OriginalSource, NewProjectOverlay))
                NewProjectOverlay.Visibility = Visibility.Collapsed;
        }

        private void NewProjectNameBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) NewProjectConfirm_Click(sender, e);
            if (e.Key == Key.Escape) NewProjectCancel_Click(sender, e);
        }

        // =====================================================================
        //  settings
        // =====================================================================

        private void Settings_Click(object sender, RoutedEventArgs e)
        {
            OpenSettings("common");
        }

        private void OpenSettings(string tab)
        {
            _settingsTab = tab;
            // The editor window can change the same shared settings while Home is hidden.
            LoadSettingsControls();
            SettingsOverlay.Visibility = Visibility.Visible;
            ClampSettingsPanel();

            _suppressSettingsTab = true;
            try
            {
                SettingsCommonTab.IsChecked = tab == "common";
                SettingsEditorTab.IsChecked = tab == "editor";
                SettingsRuntimeTab.IsChecked = tab == "runtime";
                SettingsRoomTab.IsChecked = tab == "room";
            }
            finally
            {
                _suppressSettingsTab = false;
            }

            ShowSettingsPanel(tab);
            SettingsScroll.ScrollToTop();
        }

        private void SettingsTab_Checked(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded || _suppressSettingsTab) return;
            string tab = (sender as FrameworkElement)?.Tag as string;
            if (string.IsNullOrEmpty(tab)) return;
            _settingsTab = tab;
            ShowSettingsPanel(tab);
        }

        private void ShowSettingsPanel(string tab)
        {
            if (SettingsCommonPanel == null) return;
            SettingsCommonPanel.Visibility = tab == "common" ? Visibility.Visible : Visibility.Collapsed;
            SettingsEditorPanel.Visibility = tab == "editor" ? Visibility.Visible : Visibility.Collapsed;
            SettingsRuntimePanel.Visibility = tab == "runtime" ? Visibility.Visible : Visibility.Collapsed;
            SettingsRoomPanel.Visibility = tab == "room" ? Visibility.Visible : Visibility.Collapsed;

            if (tab == "room")
            {
                BuildRoomSettings();
                SettingsScopeHint.Text = T("settings.scopeRoom");
            }
            else if (tab == "editor")
            {
                SettingsScopeHint.Text = T("settings.scopeEditor");
            }
            else if (tab == "runtime")
            {
                SettingsScopeHint.Text = T("settings.scopeRuntime");
            }
            else
            {
                SettingsScopeHint.Text = T("settings.scopeHome");
            }

            SettingsScroll.ScrollToTop();
        }

        private void SettingsClose_Click(object sender, RoutedEventArgs e)
        {
            SettingsOverlay.Visibility = Visibility.Collapsed;
        }

        private void SettingsDone_Click(object sender, RoutedEventArgs e)
        {
            SettingsOverlay.Visibility = Visibility.Collapsed;
        }

        private void SettingsBackdrop_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (ReferenceEquals(e.OriginalSource, SettingsOverlay))
                SettingsOverlay.Visibility = Visibility.Collapsed;
        }

        private void SettingsReset_Click(object sender, RoutedEventArgs e)
        {
            string languageBefore = LocalizationManager.Instance.Language;
            switch (_settingsTab)
            {
                case "editor":
                    _settings.Editor = new EditorSettings();
                    break;
                case "runtime":
                    _settings.Runtime = new RuntimeSettings();
                    break;
                case "room":
                    if (TryGetRoomSettings(out string roomId, out _, out _))
                        _settings.Rooms.Remove(roomId);
                    break;
                default:
                    _settings.Common = new CommonSettings();
                    LocalizationManager.Instance.SetLanguage(_settings.Common.Language);
                    break;
            }

            SaveSettings();
            LoadSettingsControls();
            ThemeManager.Apply(_settings.Common.Theme);
            ApplyUiScale();
            if (!string.Equals(languageBefore, LocalizationManager.Instance.Language, StringComparison.Ordinal))
            {
                ReloadLibrary(false);
                ReloadProjects(false);
                UpdateViewModeButtons();
            }
            if (_settingsTab == "room") BuildRoomSettings();
            ShowToast(T("toast.pageReset"));
        }

        private void LoadSettingsControls()
        {
            _settingsLoading = true;
            try
            {
                SelectByTag(ThemeCombo, _settings.Common.Theme);
                UiScaleSlider.Value = _settings.Common.UiScale;
                UiScaleValue.Text = _settings.Common.UiScale.ToString("0.00", CultureInfo.InvariantCulture) + "×";
                ReduceMotionSwitch.IsChecked = _settings.Common.ReduceMotion;
                SelectByTag(StartPageCombo, _settings.Common.StartPage);
                SelectByTag(LanguageCombo, LocalizationManager.Instance.Language);

                EditorGridSwitch.IsChecked = _settings.Editor.GridVisible;
                EditorSnapSwitch.IsChecked = _settings.Editor.GridSnap;
                SelectByTag(EditorGridSizeCombo, _settings.Editor.GridSize.ToString("0.##", CultureInfo.InvariantCulture));
                SelectByTag(EditorAngleCombo, _settings.Editor.AngleSnapDeg.ToString("0.##", CultureInfo.InvariantCulture));
                SelectByTag(EditorAutosaveCombo, _settings.Editor.AutosaveMinutes.ToString("0.##", CultureInfo.InvariantCulture));
                EditorCameraSlider.Value = _settings.Editor.ViewportCameraSpeed;
                EditorCameraValue.Text = _settings.Editor.ViewportCameraSpeed.ToString("0.00", CultureInfo.InvariantCulture) + "×";
                EditorStatsSwitch.IsChecked = _settings.Editor.ShowStats;

                SelectByTag(RuntimeDisplayCombo, _settings.Runtime.DisplayMode);
                LoadRuntimeGraphicsControls();
                RuntimeVSyncSwitch.IsChecked = _settings.Runtime.VSync;
                SelectByTag(RuntimeFpsCombo, _settings.Runtime.FpsCap.ToString(CultureInfo.InvariantCulture));
                RuntimePauseSwitch.IsChecked = _settings.Runtime.PauseOnFocusLoss;
                RuntimeCameraNavigationSwitch.IsChecked = _settings.Runtime.CameraNavigation;
                RuntimeVolumeSlider.Value = _settings.Runtime.MasterVolume;
                RuntimeVolumeValue.Text = Math.Round(_settings.Runtime.MasterVolume * 100).ToString("0", CultureInfo.InvariantCulture) + "%";
                RuntimeMuteSwitch.IsChecked = _settings.Runtime.Muted;
            }
            finally
            {
                _settingsLoading = false;
            }
        }

        /// <summary>Fills the quality preset and its advanced graphics rows without raising handlers.</summary>
        private void LoadRuntimeGraphicsControls()
        {
            bool loading = _settingsLoading;
            _settingsLoading = true;
            try
            {
                SelectByTag(RuntimeQualityCombo, _settings.Runtime.Quality);
                SelectByTag(RuntimeRenderScaleCombo,
                    _settings.Runtime.RenderScale.ToString(CultureInfo.InvariantCulture));
                SelectByTag(RuntimeMsaaCombo, _settings.Runtime.Msaa.ToString(CultureInfo.InvariantCulture));
                SelectByTag(RuntimePostAaCombo, _settings.Runtime.PostAa);
                SelectByTag(RuntimeTextureCombo, _settings.Runtime.TextureQuality);
                SelectByTag(RuntimeAnisoCombo,
                    _settings.Runtime.AnisotropicFiltering.ToString(CultureInfo.InvariantCulture));
                SelectByTag(RuntimeShadowsCombo, _settings.Runtime.Shadows);
            }
            finally
            {
                _settingsLoading = loading;
            }
        }

        private static void SelectByTag(ComboBox combo, string value)
        {
            if (combo == null) return;
            foreach (ComboBoxItem item in combo.Items)
            {
                if (string.Equals(item.Tag as string, value, StringComparison.Ordinal))
                {
                    combo.SelectedItem = item;
                    return;
                }
            }
            if (combo.Items.Count > 0) combo.SelectedIndex = 0;
        }

        private void CommonSetting_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (!_initialized || _settingsLoading) return;
            _settings.Common.Theme = ThemeCombo.SelectedValue as string ?? "dark";
            _settings.Common.StartPage = StartPageCombo.SelectedValue as string ?? "home";
            SaveSettings();
            ThemeManager.Apply(_settings.Common.Theme);
            UpdateViewModeButtons();
        }

        private void LanguageCombo_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (!_initialized || _settingsLoading) return;
            string code = LanguageCombo.SelectedValue as string;
            if (string.IsNullOrEmpty(code)) return;
            if (string.Equals(code, LocalizationManager.Instance.Language, StringComparison.Ordinal)) return;
            _settings.Common.Language = code;
            LocalizationManager.Instance.SetLanguage(code);
            // Data-template properties (counts, relative times) are plain getters, so rebuild the
            // views instead of waiting for property-change notifications.
            ReloadLibrary(false);
            ReloadProjects(false);
            ShowSettingsPanel(_settingsTab);
            SaveSettings();
        }

        private void CommonSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_initialized || _settingsLoading) return;
            _settings.Common.UiScale = Math.Round(e.NewValue, 2);
            UiScaleValue.Text = _settings.Common.UiScale.ToString("0.00", CultureInfo.InvariantCulture) + "×";
            ApplyUiScale();
            SaveSettings();
        }

        private void CommonToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (!_initialized || _settingsLoading) return;
            _settings.Common.ReduceMotion = ReduceMotionSwitch.IsChecked == true;
            SaveSettings();
        }

        private void EditorCombo_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (!_initialized || _settingsLoading) return;
            _settings.Editor.GridSize = TagDouble(EditorGridSizeCombo, 0.25);
            _settings.Editor.AngleSnapDeg = TagDouble(EditorAngleCombo, 15);
            _settings.Editor.AutosaveMinutes = TagDouble(EditorAutosaveCombo, 5);
            SaveSettings();
        }

        private void EditorToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (!_initialized || _settingsLoading) return;
            _settings.Editor.GridVisible = EditorGridSwitch.IsChecked == true;
            _settings.Editor.GridSnap = EditorSnapSwitch.IsChecked == true;
            _settings.Editor.ShowStats = EditorStatsSwitch.IsChecked == true;
            SaveSettings();
        }

        private void EditorSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_initialized || _settingsLoading) return;
            _settings.Editor.ViewportCameraSpeed = Math.Round(e.NewValue, 2);
            EditorCameraValue.Text = _settings.Editor.ViewportCameraSpeed.ToString("0.00", CultureInfo.InvariantCulture) + "×";
            SaveSettings();
        }

        private void RuntimeCombo_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (!_initialized || _settingsLoading) return;
            _settings.Runtime.DisplayMode = RuntimeDisplayCombo.SelectedValue as string ?? "windowed";
            _settings.Runtime.FpsCap = (int)Math.Round(TagDouble(RuntimeFpsCombo, 60));
            SaveSettings();
        }

        private void RuntimeQuality_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (!_initialized || _settingsLoading) return;
            string quality = RuntimeQualityCombo.SelectedValue as string ?? "high";
            _settings.Runtime.Quality = quality;
            // Choosing a preset rewrites every advanced value; Custom keeps what is already stored.
            if (quality != GraphicsPresets.Custom) GraphicsPresets.Apply(_settings.Runtime, quality);
            SaveSettings();
            LoadRuntimeGraphicsControls();
        }

        private void RuntimeGraphics_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (!_initialized || _settingsLoading) return;
            _settings.Runtime.RenderScale = (int)Math.Round(TagDouble(RuntimeRenderScaleCombo, 100));
            _settings.Runtime.Msaa = (int)Math.Round(TagDouble(RuntimeMsaaCombo, 4));
            _settings.Runtime.PostAa = RuntimePostAaCombo.SelectedValue as string ?? "smaa";
            _settings.Runtime.TextureQuality = RuntimeTextureCombo.SelectedValue as string ?? "full";
            _settings.Runtime.AnisotropicFiltering = (int)Math.Round(TagDouble(RuntimeAnisoCombo, 4));
            _settings.Runtime.Shadows = RuntimeShadowsCombo.SelectedValue as string ?? "medium";
            MarkRuntimeCustom();
            SaveSettings();
        }

        /// <summary>An advanced change detaches the stored quality from the four presets.</summary>
        private void MarkRuntimeCustom()
        {
            _settings.Runtime.Quality = GraphicsPresets.Custom;
            bool loading = _settingsLoading;
            _settingsLoading = true;
            try
            {
                SelectByTag(RuntimeQualityCombo, GraphicsPresets.Custom);
            }
            finally
            {
                _settingsLoading = loading;
            }
        }

        private void RuntimeToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (!_initialized || _settingsLoading) return;
            _settings.Runtime.VSync = RuntimeVSyncSwitch.IsChecked == true;
            _settings.Runtime.PauseOnFocusLoss = RuntimePauseSwitch.IsChecked == true;
            _settings.Runtime.CameraNavigation = RuntimeCameraNavigationSwitch.IsChecked == true;
            _settings.Runtime.Muted = RuntimeMuteSwitch.IsChecked == true;
            SaveSettings();
        }

        private void RuntimeSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_initialized || _settingsLoading) return;
            _settings.Runtime.MasterVolume = Math.Round(e.NewValue, 2);
            RuntimeVolumeValue.Text = Math.Round(_settings.Runtime.MasterVolume * 100).ToString("0", CultureInfo.InvariantCulture) + "%";
            SaveSettings();
        }

        private static double TagDouble(ComboBox combo, double fallback)
        {
            string text = combo == null ? null : combo.SelectedValue as string;
            double value;
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ? value : fallback;
        }

        private void ApplyUiScale()
        {
            double scale = Math.Max(0.75, Math.Min(2.0, _settings.Common.UiScale));
            // ui_scale is the application-wide zoom (settings.md section 4): the whole window layout,
            // settings panel and overlays included, is laid out in a smaller logical space and scaled up.
            if (WindowScale != null)
            {
                WindowScale.ScaleX = scale;
                WindowScale.ScaleY = scale;
            }
            ClampSettingsPanel();
        }

        private void Stage_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (HeroCard == null || StageScroll == null) return;
            double available = Math.Max(220, Math.Min(StageScroll.ActualHeight * .58, StageScroll.ActualHeight - 319));
            HeroCard.Height = Math.Max(215, Math.Min(e.NewSize.Width * .475, available));
        }

        private void UpdateCover()
        {
            HeroCard.DataContext = _heroItem;
            HeroCard.Visibility = _showCover && _heroItem != null && !HasActiveFilter
                ? Visibility.Visible : Visibility.Collapsed;
            CoverToggle.IsEnabled = _heroItem != null && !HasActiveFilter;
        }

        private void CoverToggle_Click(object sender, RoutedEventArgs e)
        {
            _showCover = !_showCover;
            Loc.SetToolTip(CoverToggle, _showCover ? "library.compact" : "library.expand");
            UpdateCover();
        }

        private void PlaybackMode_Checked(object sender, RoutedEventArgs e)
        {
            _playbackSurface = (sender as FrameworkElement)?.Tag as string;
            if (LaunchText == null) return;
            Loc.SetKey(LaunchText, _playbackSurface switch
            {
                "wallpaper" => "library.applyWallpaper",
                "window" => "library.startWindow",
                "pet" => "library.startPet",
                _ => "library.play"
            });
        }

        private void OpenProjectFolder_Click(object sender, RoutedEventArgs e)
        {
            var picker = new OpenFolderDialog { Title = T("library.openProjectHint") };
            if (picker.ShowDialog(this) != true) return;
            try
            {
                var project = _projects.Register(picker.FolderName);
                ReloadProjects(false);
                SelectProjectItem(project, true);
                OpenProject(project);
            }
            catch (Exception ex)
            {
                ShellLog.Error("Could not open project", ex);
                ShowMessage(T("dialog.openEditorFailed"), ex.Message);
            }
        }

        private void SettingsOverlay_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            ClampSettingsPanel();
        }

        private void ClampSettingsPanel()
        {
            if (SettingsOverlay == null || SettingsPanel == null) return;
            SettingsPanel.MaxWidth = Math.Max(420, SettingsOverlay.ActualWidth - 64);
            SettingsPanel.MaxHeight = Math.Max(320, SettingsOverlay.ActualHeight - 64);
        }

        private void SaveSettings()
        {
            if (!SettingsStore.Save(_paths, _settings))
                ShowToast(T("toast.settingsSaveFailed"));
        }

        /// <summary>
        /// The player's pause layer changes the shared settings while Home is minimized. When the
        /// session ends (or fails), merge that change set and refresh what depends on it.
        /// </summary>
        private void ApplyPlayerSettings()
        {
            if (!SettingsStore.ApplyPending(_paths, _settings)) return;
            string languageBefore = LocalizationManager.Instance.Language;
            LocalizationManager.Instance.SetLanguage(_settings.Common.Language);
            ThemeManager.Apply(_settings.Common.Theme);
            ApplyUiScale();
            LoadSettingsControls();
            if (!string.Equals(languageBefore, LocalizationManager.Instance.Language, StringComparison.Ordinal))
            {
                ReloadLibrary(false);
                ReloadProjects(false);
                UpdateViewModeButtons();
            }
        }

        // =====================================================================
        //  author room settings
        // =====================================================================

        private void BuildRoomSettings()
        {
            if (RoomSettingsHost == null) return;
            RoomSettingsHost.Children.Clear();
            _roomRefreshActions.Clear();

            if (!TryGetRoomSettings(out string roomId, out string title, out AuthorSettingsDocument document))
            {
                RoomSettingsTitle.Text = T("room.title");
                RoomSettingsSummary.Text = T("room.selectFirst");
                RoomSettingsWarnings.Text = string.Empty;
                RoomSettingsWarnings.Visibility = Visibility.Collapsed;
                RoomSettingsEmpty.Visibility = Visibility.Visible;
                return;
            }

            RoomSettingsTitle.Text = TF("room.titleNamed", ("title", title));
            RoomSettingsSummary.Text = document == null
                ? T("room.noSettings")
                : T("room.settingsBody");
            RoomSettingsWarnings.Text = document == null || document.Warnings == null || document.Warnings.Count == 0
                ? string.Empty
                : string.Join(" ", document.Warnings);
            RoomSettingsWarnings.Visibility = string.IsNullOrEmpty(RoomSettingsWarnings.Text)
                ? Visibility.Collapsed
                : Visibility.Visible;

            if (document == null || document.VisibleCount == 0)
            {
                RoomSettingsEmpty.Visibility = Visibility.Visible;
                return;
            }

            RoomSettingsEmpty.Visibility = Visibility.Collapsed;
            _generatingRoomSettings = true;
            try
            {
                var resolver = new AuthorSettingsResolver(document, RoomOverrides(roomId));
                var featureValues = new Dictionary<string, bool>(StringComparer.Ordinal);
                foreach (var feature in document.Features)
                    featureValues[feature.Id] = resolver.IsFeatureOn(feature.Id);

                // settings.md section 7.6: search matches author labels verbatim, features come first,
                // then settings; each list is grouped by the author's group, ordered by the smallest
                // order in the group, then by label.
                string query = RoomSettingsSearch == null ? null : RoomSettingsSearch.Text;
                query = query == null ? null : query.Trim();
                bool MatchesLabel(string label)
                {
                    return string.IsNullOrEmpty(query)
                        || (label ?? string.Empty).IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0;
                }

                var features = document.Features
                    .Where(feature => feature != null && MatchesLabel(feature.Label))
                    .ToList();
                var settings = document.Settings
                    .Where(setting => setting != null && MatchesLabel(setting.Label))
                    .ToList();
                if (features.Count == 0 && settings.Count == 0)
                {
                    RoomSettingsHost.Children.Add(new TextBlock
                    {
                        Text = TF("room.noMatch", ("query", query)),
                        Style = (Style)FindResource("SettingHelp")
                    });
                    return;
                }

                bool firstGroup = true;
                foreach (var group in GroupByAuthorOrder(features, feature => feature.Group, feature => feature.Order, T("room.groupFeatures")))
                {
                    var items = group.ToList();
                    int modified = items.Count(feature => resolver.IsModified(feature.Id));
                    AddGroupHeader(group.Key, modified,
                        () => ResetRoomOverrides(roomId, items.Select(feature => feature.Binding)), ref firstGroup);
                    foreach (var feature in items
                                 .OrderBy(feature => feature.Order)
                                 .ThenBy(feature => feature.Label, StringComparer.CurrentCulture))
                    {
                        AddFeatureRow(roomId, feature, featureValues, resolver);
                    }
                }

                foreach (var group in GroupByAuthorOrder(settings, setting => setting.Group, setting => setting.Order, T("room.groupSettings")))
                {
                    var items = group.ToList();
                    int modified = items.Count(setting => resolver.IsModified(setting.Id));
                    AddGroupHeader(group.Key, modified,
                        () => ResetRoomOverrides(roomId, items.Select(setting => setting.Binding)), ref firstGroup);
                    foreach (var setting in items
                                 .OrderBy(setting => setting.Order)
                                 .ThenBy(setting => setting.Label, StringComparer.CurrentCulture))
                    {
                        AddAuthorSettingRow(roomId, setting, featureValues, resolver);
                    }
                }
            }
            finally
            {
                _generatingRoomSettings = false;
            }
        }

        private void AddGroupHeader(string title, int modified, Action resetGroup, ref bool firstGroup)
        {
            var header = new Grid { Margin = new Thickness(0, firstGroup ? 0 : 22, 0, 10) };
            header.ColumnDefinitions.Add(new ColumnDefinition());
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.Children.Add(new TextBlock
            {
                Text = title,
                Style = (Style)FindResource("SectionTitle")
            });

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (modified > 0 && resetGroup != null)
            {
                actions.Children.Add(new TextBlock
                {
                    Text = TF("room.modifiedCount", ("count", modified)),
                    Style = (Style)FindResource("TinyCaption"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 6, 0)
                });
                var reset = new Button
                {
                    Style = (Style)FindResource("GhostButton"),
                    Content = T("room.restoreGroup"),
                    Height = 24,
                    Padding = new Thickness(8, 0, 8, 0),
                    FontSize = 11.5
                };
                reset.Click += (_, __) => resetGroup();
                actions.Children.Add(reset);
            }

            Grid.SetColumn(actions, 1);
            header.Children.Add(actions);
            RoomSettingsHost.Children.Add(header);
            firstGroup = false;
        }

        private void ResetRoomOverride(string roomId, string binding)
        {
            if (string.IsNullOrEmpty(binding)) return;
            SetRoomOverride(roomId, binding, null, true);
            SaveSettings();
            BuildRoomSettings();
        }

        private void ResetRoomOverrides(string roomId, IEnumerable<string> bindings)
        {
            bool changed = false;
            Dictionary<string, JsonNode> values;
            if (_settings.Rooms.TryGetValue(roomId, out values))
            {
                foreach (string binding in bindings)
                    if (!string.IsNullOrEmpty(binding) && values.Remove(binding)) changed = true;
                if (values.Count == 0) _settings.Rooms.Remove(roomId);
            }
            if (!changed) return;
            SaveSettings();
            BuildRoomSettings();
        }

        private void RoomSettingsSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (RoomSettingsSearchHint != null)
            {
                RoomSettingsSearchHint.Visibility = string.IsNullOrEmpty(RoomSettingsSearch.Text)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
            if (!_initialized || _generatingRoomSettings) return;
            BuildRoomSettings();
        }

        private static IEnumerable<IGrouping<string, T>> GroupByAuthorOrder<T>(
            IEnumerable<T> items, Func<T, string> group, Func<T, int> order, string fallback)
        {
            return items
                .GroupBy(item => string.IsNullOrEmpty(group(item)) ? fallback : group(item), StringComparer.CurrentCulture)
                .OrderBy(entries => entries.Min(order))
                .ThenBy(entries => entries.Key, StringComparer.CurrentCulture);
        }

        private void AddFeatureRow(string roomId, AuthorFeature feature, Dictionary<string, bool> featureValues,
            AuthorSettingsResolver resolver)
        {
            var row = CreateSettingRow(feature.Label, feature.Description, resolver.IsModified(feature.Id),
                () => ResetRoomOverride(roomId, feature.Binding), out Grid right, out StackPanel left);
            var toggle = new CheckBox
            {
                Style = (Style)FindResource("Switch"),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                IsChecked = resolver.IsFeatureOn(feature.Id)
            };
            RoutedEventHandler changed = (_, __) =>
            {
                if (_generatingRoomSettings) return;
                bool value = toggle.IsChecked == true;
                SetRoomOverride(roomId, feature.Binding, JsonValue.Create(value), value == feature.Default);
                featureValues[feature.Id] = value;
                SaveSettings();
                foreach (var refresh in _roomRefreshActions.ToList()) refresh();
                BuildRoomSettings();
            };
            toggle.Checked += changed;
            toggle.Unchecked += changed;

            if (feature.Requires != null && feature.Requires.Count > 0)
            {
                toggle.ToolTip = resolver.GetUnavailableReason(feature.Id);
                Action refreshFeature = () =>
                {
                    bool enabled = AreRequirementsMet(featureValues, feature.Requires);
                    toggle.IsEnabled = enabled;
                    row.Opacity = enabled ? 1.0 : 0.45;
                };
                _roomRefreshActions.Add(refreshFeature);
                refreshFeature();
            }

            right.Children.Add(toggle);
            RoomSettingsHost.Children.Add(row);
        }

        private void AddAuthorSettingRow(string roomId, AuthorSetting setting, Dictionary<string, bool> featureValues,
            AuthorSettingsResolver resolver)
        {
            var row = CreateSettingRow(setting.Label, setting.Description, resolver.IsModified(setting.Id),
                () => ResetRoomOverride(roomId, setting.Binding), out Grid right, out StackPanel left);
            FrameworkElement control = null;

            if (setting.Type == "toggle")
            {
                var toggle = new CheckBox
                {
                    Style = (Style)FindResource("Switch"),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsChecked = resolver.GetToggle(setting.Id)
                };
                RoutedEventHandler changed = (_, __) =>
                {
                    if (_generatingRoomSettings) return;
                    bool value = toggle.IsChecked == true;
                    SetRoomOverride(roomId, setting.Binding, JsonValue.Create(value), value == setting.DefaultBool);
                    SaveSettings();
                    BuildRoomSettings();
                };
                toggle.Checked += changed;
                toggle.Unchecked += changed;
                control = toggle;
                right.Children.Add(toggle);
            }
            else if (setting.Type == "choice")
            {
                var combo = new ComboBox
                {
                    Style = (Style)FindResource("AppComboBox"),
                    Width = 180,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                    ItemsSource = setting.Choices,
                    DisplayMemberPath = "Label",
                    SelectedValuePath = "Id"
                };
                combo.SelectedValue = resolver.GetChoice(setting.Id);
                combo.SelectionChanged += (_, __) =>
                {
                    if (_generatingRoomSettings) return;
                    string value = combo.SelectedValue as string;
                    if (string.IsNullOrEmpty(value)) return;
                    SetRoomOverride(roomId, setting.Binding, JsonValue.Create(value), string.Equals(value, setting.DefaultString, StringComparison.Ordinal));
                    SaveSettings();
                    BuildRoomSettings();
                };
                control = combo;
                right.Children.Add(combo);
            }
            else
            {
                double minimum = setting.Min ?? 0;
                double maximum = setting.Max ?? 1;
                double step = setting.Step.HasValue && setting.Step.Value > 0 ? setting.Step.Value : 0.05;
                double current = resolver.GetNumber(setting.Id);
                if (current < minimum) current = minimum;
                if (current > maximum) current = maximum;

                var valueGrid = new Grid { Width = 200, HorizontalAlignment = HorizontalAlignment.Right };
                valueGrid.ColumnDefinitions.Add(new ColumnDefinition());
                valueGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
                var slider = new Slider
                {
                    Style = (Style)FindResource("AppSlider"),
                    Minimum = minimum,
                    Maximum = maximum,
                    SmallChange = step,
                    LargeChange = step * 2,
                    TickFrequency = step,
                    IsSnapToTickEnabled = true,
                    Value = current,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var valueLabel = new TextBlock
                {
                    Style = (Style)FindResource("Caption"),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center
                };
                valueLabel.Text = FormatAuthorNumber(current, setting.Unit);
                slider.ValueChanged += (_, args) =>
                {
                    valueLabel.Text = FormatAuthorNumber(args.NewValue, setting.Unit);
                    if (_generatingRoomSettings) return;
                    double value = Math.Round(args.NewValue, 3);
                    SetRoomOverride(roomId, setting.Binding, JsonValue.Create(value),
                        Math.Abs(value - setting.DefaultNumber) < 0.0005);
                    SaveSettings();
                };
                // Rebuilding on every tick would fight the drag; refresh the modified markers once it ends.
                slider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, __) =>
                {
                    if (!_generatingRoomSettings) BuildRoomSettings();
                }));
                Grid.SetColumn(valueLabel, 1);
                valueGrid.Children.Add(slider);
                valueGrid.Children.Add(valueLabel);
                control = slider;
                right.Children.Add(valueGrid);
            }

            if (control != null && setting.Requires != null && setting.Requires.Count > 0)
            {
                control.ToolTip = resolver.GetUnavailableReason(setting.Id);
                Action refresh = () =>
                {
                    bool enabled = AreRequirementsMet(featureValues, setting.Requires);
                    control.IsEnabled = enabled;
                    row.Opacity = enabled ? 1.0 : 0.45;
                };
                _roomRefreshActions.Add(refresh);
                refresh();
            }

            RoomSettingsHost.Children.Add(row);
        }

        private Grid CreateSettingRow(string label, string description, bool modified, Action resetDefault,
            out Grid right, out StackPanel left)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 18) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });

            left = new StackPanel();
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
            if (modified)
            {
                // settings.md section 7.6: an item that differs from the author default carries a dot.
                titleRow.Children.Add(new Border
                {
                    Width = 6,
                    Height = 6,
                    CornerRadius = new CornerRadius(3),
                    Background = (Brush)FindResource("AccentBrush"),
                    Margin = new Thickness(0, 0, 6, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            titleRow.Children.Add(new TextBlock
            {
                Text = label ?? string.Empty,
                Style = (Style)FindResource("SettingLabel")
            });
            if (modified && resetDefault != null)
            {
                var reset = new Button
                {
                    Style = (Style)FindResource("GhostButton"),
                    Content = T("room.restore"),
                    Height = 20,
                    Padding = new Thickness(6, 0, 6, 0),
                    FontSize = 11,
                    Margin = new Thickness(8, 0, 0, 0),
                    ToolTip = T("room.restoreTooltip")
                };
                reset.Click += (_, __) => resetDefault();
                titleRow.Children.Add(reset);
            }
            left.Children.Add(titleRow);
            if (!string.IsNullOrWhiteSpace(description))
            {
                var help = new TextBlock
                {
                    Text = description,
                    Style = (Style)FindResource("SettingHelp"),
                    Margin = new Thickness(0, 3, 0, 0)
                };
                left.Children.Add(help);
            }

            right = new Grid();
            Grid.SetColumn(right, 1);
            row.Children.Add(left);
            row.Children.Add(right);
            return row;
        }

        private bool TryGetRoomSettings(out string roomId, out string title, out AuthorSettingsDocument document)
        {
            if (_selectedItem is LibraryItem libraryItem)
            {
                roomId = libraryItem.Id;
                title = libraryItem.Title;
                document = libraryItem.AuthorSettings;
                return true;
            }
            if (_selectedItem is ProjectItem projectItem)
            {
                roomId = projectItem.Manifest != null && !string.IsNullOrEmpty(projectItem.Manifest.Id)
                    ? projectItem.Manifest.Id
                    : projectItem.Room != null && !string.IsNullOrEmpty(projectItem.Room.Id)
                        ? projectItem.Room.Id
                        : IOPath.GetFileName(projectItem.Path);
                title = projectItem.Title;
                document = projectItem.AuthorSettings;
                return true;
            }

            roomId = null;
            title = null;
            document = null;
            return false;
        }

        private Dictionary<string, JsonNode> RoomOverrides(string roomId)
        {
            if (string.IsNullOrEmpty(roomId)) return null;
            Dictionary<string, JsonNode> values;
            return _settings.Rooms.TryGetValue(roomId, out values) ? values : null;
        }

        private void SetRoomOverride(string roomId, string id, JsonNode value, bool isDefault)
        {
            if (string.IsNullOrEmpty(roomId) || string.IsNullOrEmpty(id)) return;
            Dictionary<string, JsonNode> values;
            if (!_settings.Rooms.TryGetValue(roomId, out values))
            {
                if (isDefault) return;
                values = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
                _settings.Rooms[roomId] = values;
            }

            if (isDefault)
            {
                values.Remove(id);
                if (values.Count == 0) _settings.Rooms.Remove(roomId);
            }
            else
            {
                values[id] = value;
            }
        }

        private static bool AreRequirementsMet(Dictionary<string, bool> values, List<string> requires)
        {
            if (requires == null || requires.Count == 0) return true;
            foreach (string required in requires)
            {
                bool value;
                if (!values.TryGetValue(required, out value) || !value) return false;
            }
            return true;
        }

        private static string FormatAuthorNumber(double value, string unit)
        {
            string text = value.ToString("0.##", CultureInfo.InvariantCulture);
            return string.IsNullOrEmpty(unit) ? text : text + unit;
        }

        // =====================================================================
        //  overlays / dialog / toast
        // =====================================================================

        private void About_Click(object sender, RoutedEventArgs e)
        {
            AboutDataPath.Text = _paths.Root;
            AboutOverlay.Visibility = Visibility.Visible;
        }

        private void AboutClose_Click(object sender, RoutedEventArgs e)
        {
            AboutOverlay.Visibility = Visibility.Collapsed;
        }

        private void AboutBackdrop_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (ReferenceEquals(e.OriginalSource, AboutOverlay))
                AboutOverlay.Visibility = Visibility.Collapsed;
        }

        private void ShowMessage(string title, string message, string details = null)
        {
            ShowDialogInternal(title, message, T("dialog.close"), null, null, details);
        }

        private void ShowDialogInternal(string title, string message, string primaryText, Action primary, string secondaryText, string details)
        {
            DialogTitle.Text = title;
            DialogMessage.Text = message;
            DialogPrimary.Content = primaryText ?? T("dialog.ok");
            DialogSecondary.Content = secondaryText ?? T("dialog.cancel");
            DialogSecondary.Visibility = string.IsNullOrEmpty(secondaryText) ? Visibility.Collapsed : Visibility.Visible;
            DialogDetails.Text = details ?? string.Empty;
            DialogDetailsScroll.Visibility = string.IsNullOrEmpty(details) ? Visibility.Collapsed : Visibility.Visible;
            DialogCopyDetails.Visibility = string.IsNullOrEmpty(details) ? Visibility.Collapsed : Visibility.Visible;
            _dialogPrimaryAction = primary;
            DialogOverlay.Visibility = Visibility.Visible;
        }

        private void DialogCopyDetails_Click(object sender, RoutedEventArgs e)
        {
            string text = DialogDetails.Text ?? string.Empty;
            if (text.Length == 0) return;
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    Clipboard.SetText(text);
                    ShowToast(T("toast.copiedDetails"));
                    return;
                }
                catch (Exception ex)
                {
                    // The clipboard is a shared OS resource; another app can hold it for a moment.
                    if (attempt >= 2)
                    {
                        ShellLog.Error("Could not copy dialog details", ex);
                        return;
                    }
                    System.Threading.Thread.Sleep(40);
                }
            }
        }

        private void DialogPrimary_Click(object sender, RoutedEventArgs e)
        {
            Action action = _dialogPrimaryAction;
            _dialogPrimaryAction = null;
            DialogOverlay.Visibility = Visibility.Collapsed;
            if (action != null) action();
        }

        private void DialogSecondary_Click(object sender, RoutedEventArgs e)
        {
            _dialogPrimaryAction = null;
            DialogOverlay.Visibility = Visibility.Collapsed;
        }

        private void DialogBackdrop_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (ReferenceEquals(e.OriginalSource, DialogOverlay))
            {
                _dialogPrimaryAction = null;
                DialogOverlay.Visibility = Visibility.Collapsed;
            }
        }

        private void ShowToast(string message)
        {
            ToastText.Text = message;
            Toast.Visibility = Visibility.Visible;
            _toastTimer.Stop();
            _toastTimer.Start();

            if (_settings.Common.ReduceMotion)
            {
                Toast.BeginAnimation(OpacityProperty, null);
                Toast.Opacity = 1;
                return;
            }

            Toast.Opacity = 0;
            Toast.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
        }

        private void ToastTimer_Tick(object sender, EventArgs e)
        {
            _toastTimer.Stop();
            if (_settings.Common.ReduceMotion)
            {
                Toast.BeginAnimation(OpacityProperty, null);
                Toast.Opacity = 0;
                Toast.Visibility = Visibility.Collapsed;
                return;
            }

            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(180));
            fade.Completed += (_, __) =>
            {
                Toast.Visibility = Visibility.Collapsed;
                Toast.Opacity = 0;
            };
            Toast.BeginAnimation(OpacityProperty, fade);
        }

        // =====================================================================
        //  window chrome / keyboard
        // =====================================================================

        private void Window_StateChanged(object sender, EventArgs e)
        {
            if (MaxGlyph == null) return;
            MaxGlyph.Text = WindowState == WindowState.Maximized ? "" : "";
            WindowBorder.BorderThickness = WindowState == WindowState.Maximized ? new Thickness(0) : new Thickness(1);
        }

        private void Minimize_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void Maximize_Click(object sender, RoutedEventArgs e)
        {
            ToggleMaximize();
        }

        private void ToggleMaximize()
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void DragArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (IsInteractiveSource(e.OriginalSource as DependencyObject)) return;
            if (e.ClickCount == 2)
            {
                ToggleMaximize();
                e.Handled = true;
                return;
            }
            if (e.ButtonState != MouseButtonState.Pressed) return;
            try { DragMove(); }
            catch { }
        }

        private void HeroCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (IsInteractiveSource(e.OriginalSource as DependencyObject)) return;
            if (_heroItem == null) return;
            SelectLibraryItem(_heroItem, true);
            if (e.ClickCount == 2) Play(_heroItem);
        }

        private static bool IsInteractiveSource(DependencyObject source)
        {
            return FindAncestor<ButtonBase>(source) != null ||
                   FindAncestor<TextBoxBase>(source) != null ||
                   FindAncestor<ComboBox>(source) != null ||
                   FindAncestor<Slider>(source) != null;
        }

        private static T FindAncestor<T>(DependencyObject source) where T : DependencyObject
        {
            while (source != null)
            {
                var match = source as T;
                if (match != null) return match;
                if (source is Visual || source is System.Windows.Media.Media3D.Visual3D)
                {
                    source = VisualTreeHelper.GetParent(source);
                    continue;
                }
                var content = source as ContentElement;
                source = content == null ? null : ContentOperations.GetParent(content);
            }
            return null;
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                if (DialogOverlay.Visibility == Visibility.Visible)
                {
                    _dialogPrimaryAction = null;
                    DialogOverlay.Visibility = Visibility.Collapsed;
                    e.Handled = true;
                }
                else if (NewProjectOverlay.Visibility == Visibility.Visible)
                {
                    NewProjectOverlay.Visibility = Visibility.Collapsed;
                    e.Handled = true;
                }
                else if (AboutOverlay.Visibility == Visibility.Visible)
                {
                    AboutOverlay.Visibility = Visibility.Collapsed;
                    e.Handled = true;
                }
                else if (SettingsOverlay.Visibility == Visibility.Visible)
                {
                    SettingsOverlay.Visibility = Visibility.Collapsed;
                    e.Handled = true;
                }
                return;
            }

            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                if (e.Key == Key.F || e.Key == Key.K)
                {
                    SearchBox.Focus();
                    SearchBox.SelectAll();
                    e.Handled = true;
                }
                else if (e.Key == Key.I || e.Key == Key.O)
                {
                    Import_Click(sender, e);
                    e.Handled = true;
                }
                else if (e.Key == Key.N)
                {
                    NewProject_Click(sender, e);
                    e.Handled = true;
                }
                else if (e.Key == Key.OemComma)
                {
                    OpenSettings("common");
                    e.Handled = true;
                }
                return;
            }

            if (e.Key == Key.F5 && _selectedItem is LibraryItem item)
            {
                Play(item);
                e.Handled = true;
            }
        }

        // =====================================================================
        //  helpers
        // =====================================================================

        private sealed class LibraryComparer : IComparer
        {
            private readonly string _mode;

            public LibraryComparer(string mode)
            {
                _mode = mode;
            }

            public int Compare(object x, object y)
            {
                var left = x as LibraryItem;
                var right = y as LibraryItem;
                if (left == null && right == null) return 0;
                if (left == null) return 1;
                if (right == null) return -1;

                int compare;
                if (_mode == "title")
                {
                    compare = StringComparer.CurrentCultureIgnoreCase.Compare(left.Title, right.Title);
                }
                else if (_mode == "installed")
                {
                    compare = Nullable.Compare(right.InstalledAt, left.InstalledAt);
                }
                else
                {
                    compare = Nullable.Compare(right.LastPlayed, left.LastPlayed);
                }

                if (compare != 0) return compare;
                return StringComparer.CurrentCultureIgnoreCase.Compare(left.Title, right.Title);
            }
        }

    }
}
