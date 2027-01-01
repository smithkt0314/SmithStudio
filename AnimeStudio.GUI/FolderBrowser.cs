using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AnimeStudio.GUI
{
    /// <summary>Virtual folder list: only the most recent 128 display rows live in RAM.</summary>
    internal sealed partial class FolderBrowser : Form
    {
        private const int PageSize = 500;
        private readonly MainForm parent;
        private readonly string folder;
        private readonly Game requestedGame;
        internal CatalogInput Input { get; }
        internal GameType? CatalogGameType => catalog?.Game.Type;
        private readonly ListView list = new() { Dock = DockStyle.Fill, View = View.Details, VirtualMode = true,
            FullRowSelect = true, MultiSelect = true, HideSelection = false, ShowItemToolTips = true, HeaderStyle = ColumnHeaderStyle.Clickable };
        private static readonly string[] ColumnTitles = { "Name", "Container", "Type", "PathID", "Serialized bytes", "Source" };
        private readonly TextBox search = new() { Width = 220, PlaceholderText = "Search name, container, source or PathID" };
        private readonly Button type = new() { AutoSize = true, MinimumSize = new Size(130, 0), Text = "All types \u25be" };
        private readonly ContextMenuStrip typeMenu = new();
        private readonly ToolStripMenuItem allTypes = new("All types") { Checked = true };
        private readonly ToolStripMenuItem spineType = new("Spine") { CheckOnClick = true, ToolTipText = "SkeletonData assets (MonoBehaviour)" };
        private readonly Dictionary<ClassIDType, ToolStripMenuItem> typeItems = new();
        private readonly ComboBox exportType = new() { Width = 90, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly Button find = new() { Text = "Search", AutoSize = true };
        private readonly Button open = new() { Text = "Preview selected", AutoSize = true };
        private readonly Button showClips = new() { Text = "Show clips", AutoSize = true, Enabled = false };
        private readonly Button register = new() { Text = "Register Animator", AutoSize = true, Enabled = false };
        private readonly Button allAssets = new() { Text = "All assets", AutoSize = true, Visible = false };
        private readonly Button exportSelected = new() { Text = "Export selected", AutoSize = true, Enabled = false };
        private readonly Button clearSelection = new() { Text = "Clear selection", AutoSize = true, Enabled = false };
        private readonly Button export = new() { Text = "Export matching", AutoSize = true };
        private readonly Button cancel = new() { Text = "Cancel", AutoSize = true, Enabled = false };
        private readonly Button firstPage = new() { Text = "First", AutoSize = true };
        private readonly Button previousPage = new() { Text = "Previous", AutoSize = true };
        private readonly Button nextPage = new() { Text = "Next", AutoSize = true };
        private readonly Button lastPage = new() { Text = "Last", AutoSize = true };
        private readonly Label status = new() { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(5) };
        private readonly Label selection = new() { Dock = DockStyle.Bottom, Height = 38, Padding = new Padding(5, 2, 5, 2) };
        private readonly ProgressBar progress = new() { Dock = DockStyle.Bottom, Height = 15 };
        private readonly Dictionary<int, ListViewItem> rows = new();
        private readonly System.Windows.Forms.Timer previewTimer = new() { Interval = 200 };
        private bool previewPending;
        private bool previewRunning;
        private CancellationTokenSource operation;
        private FolderAssetCatalog catalog;
        private bool busy;
        private bool closeRequested;
        private int pageStart;
        private int[] pageRows = Array.Empty<int>();
        // One bit per catalog entry, never asset objects or source-path copies.
        private BitArray selected = new(0);
        private int selectedCount;
        private bool restoringSelection;
        private BitArray compatibleClips;
        public bool IsBusy => busy || scanning;
        internal bool IsScanning => scanning;
        public string FolderPath => folder;
        private readonly TaskCompletionSource<bool> ready = new();
        public Task<bool> Ready => ready.Task;
        private TaskCompletionSource<bool> idle;
        internal async Task WaitForIdleAsync()
        {
            // Explicit Library requests take precedence over a queued list preview.
            ClearPendingPreview();
            while(busy)await idle.Task;
            if(closeRequested || IsDisposed)throw new OperationCanceledException("원본 폴더가 닫혔습니다.");
            ClearPendingPreview();
        }

        public FolderBrowser(MainForm parent, string folder, Game game)
            : this(parent, new CatalogInput(new[] { folder }), game) { }

        internal FolderBrowser(MainForm parent, CatalogInput input, Game game)
        {
            this.parent = parent;
            Input = input;
            folder = input.Location;
            requestedGame = game;
            TopLevel = false;
            FormBorderStyle = FormBorderStyle.None;
            Dock = DockStyle.Fill;
            Name = "folderBrowser";
            Text = "SmithStudio - " + input.Label;
            var toolbar = BuildToolbar();
            Control relocateRow = null;
            if (input.MapPath != null || input.CabMapPath != null)
            {
                var relocate = new Button { Text = "Relocate sources…", AutoSize = true };
                StudioUi.Button(relocate);
                relocate.Click += (_, _) =>
                {
                    if (IsBusy) return;
                    using var dialog = new FolderBrowserDialog { Description = "Select the folder containing the Map's source files", UseDescriptionForTitle = true };
                    if (dialog.ShowDialog(parent) == DialogResult.OK) parent.RelocateCatalogSources(Input, dialog.SelectedPath);
                };
                var row = StudioUi.Row(relocate);
                relocateRow = row; row.Dock = DockStyle.Bottom;
            }
            register.Click += async (_, _) =>
            {
                try { await RegisterSelectedAnimators(); }
                catch (Exception error) { status.Text = error.Message; Logger.Warning(error.Message); }
            };
            typeMenu.Items.Add(allTypes);
            typeMenu.Closing += (_, e) => { if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked) e.Cancel = true; };
            allTypes.Click += (_, _) =>
            {
                foreach (var item in typeItems.Values) item.Checked = false;
                spineType.Checked = false;
                UpdateTypeCaption();
            };
            typeMenu.Items.Add(spineType);
            spineType.CheckedChanged += (_, _) => UpdateTypeCaption();
            typeMenu.Items.Add(new ToolStripSeparator());
            var applyTypes = new ToolStripMenuItem("Apply filters");
            applyTypes.Click += async (_, _) => { typeMenu.Close(); await Filter(); };
            typeMenu.Items.Add(applyTypes);
            type.Click += (_, _) => typeMenu.Show(type, new Point(0, type.Height));
            exportType.Items.AddRange(Enum.GetNames<ExportType>());
            exportType.SelectedItem = nameof(ExportType.Convert);
            list.Columns.Add("Name", 245);
            list.Columns.Add("Container", 265);
            list.Columns.Add("Type", 115);
            list.Columns.Add("PathID", 145);
            list.Columns.Add("Serialized bytes", 110);
            list.Columns.Add("Source", 450);
            list.RetrieveVirtualItem += RetrieveRow;
            list.ColumnClick += async (_, e) => await Sort(e.Column);
            list.SelectedIndexChanged += (_, _) => SelectionChanged();
            list.VirtualItemsSelectionRangeChanged += (_, _) => SelectionChanged();
            previewTimer.Tick += async (_, _) => await OpenPendingPreview();
            list.DoubleClick += async (_, _) => await OpenSelected();
            list.KeyDown += async (_, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await OpenSelected(); }
                else if (e.Control && e.KeyCode == Keys.A)
                {
                    e.SuppressKeyPress = true;
                    list.BeginUpdate();
                    restoringSelection = true;
                    try { for (int i = 0; i < list.VirtualListSize; i++) list.SelectedIndices.Add(i); }
                    finally { restoringSelection = false; list.EndUpdate(); }
                    SelectionChanged();
                }
            };
            find.Click += async (_, _) => await Filter();
            search.KeyDown += async (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await Filter(); } };
            open.Click += async (_, _) => await OpenSelected();
            showClips.Click += async (_, _) =>
            {
                if (busy || scanning || !parent.CanShowAnimationClips) return;
                // An explicit request also works with the optional automatic
                // model preview disabled (its default setting).
                if (!parent.HasAnimationModel)
                    await Run(_ => { parent.LoadSelectedAnimationModel(); return Task.CompletedTask; }, isPreview: true);
                if (!parent.HasAnimationModel || closeRequested) return;
                await FindCompatibleClips();
            };
            allAssets.Click += async (_, _) =>
            {
                if (busy) return;
                search.Text = string.Empty;
                foreach (var item in typeItems.Values) item.Checked = false;
                spineType.Checked = false;
                await Filter();
            };
            export.Click += async (_, _) => await ExportAssets(ExportFilter.Filtered);
            exportSelected.Click += async (_, _) => await ExportAssets(ExportFilter.Selected);
            clearSelection.Click += (_, _) =>
            {
                ClearPendingPreview();
                selected.SetAll(false);
                selectedCount = 0;
                restoringSelection = true;
                try { list.SelectedIndices.Clear(); }
                finally { restoringSelection = false; }
                UpdateSelection();
            };
            cancel.Click += (_, _) => { ClearPendingPreview(); if (busy) operation?.Cancel(); else scanCancellation?.Cancel(); };
            firstPage.Click += (_, _) => ChangePage(0);
            previousPage.Click += (_, _) => ChangePage(pageStart - PageSize);
            nextPage.Click += (_, _) => ChangePage(pageStart + PageSize);
            lastPage.Click += (_, _) => ChangePage(((catalog?.Count ?? 1) - 1) / PageSize * PageSize);
            Controls.Add(list);
            if (relocateRow != null) Controls.Add(relocateRow);
            Controls.Add(progress);
            Controls.Add(selection);
            Controls.Add(status);
            Controls.Add(scanStatus);
            Controls.Add(StudioUi.Row(firstPage, previousPage, nextPage, lastPage));
            Controls[Controls.Count - 1].Dock = DockStyle.Bottom;
            Controls.Add(toolbar);
            Shown += (_, _) => toolbar.PerformLayout();
            StudioUi.Apply(this);
            StudioUi.Apply(typeMenu);
            StudioUi.Button(exportSelected, primary: true);
            BackColor = StudioUi.Background;
            progress.Height = 4;
            selection.Height = 45; selection.Padding = new Padding(12, 5, 12, 3);
            selection.BackColor = status.BackColor = scanStatus.BackColor = StudioUi.Background;
            status.Padding = scanStatus.Padding = new Padding(12, 5, 12, 5);
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            UpdateSelection();
            Shown += async (_, _) => await Build();
            liveTimer.Tick += (_, _) => UpdateLiveCatalog();
            FormClosing += (_, e) =>
            {
                ClearPendingPreview();
                closeRequested = true;
                if (!busy && !scanning) return;
                operation?.Cancel();
                scanCancellation?.Cancel();
                e.Cancel = true;
            };
            FormClosed += (_, _) =>
            {
                ready.TrySetResult(false);
                var closingCatalog = catalog;
                catalog = null;
                restoringSelection = true;
                list.VirtualListSize = 0;
                pageRows = Array.Empty<int>();
                selected = new BitArray(0);
                selectedCount = 0;
                rows.Clear();
                parent.ReleaseCatalogPreview(closingCatalog);
                closingCatalog?.Dispose();
                operation?.Dispose();
                previewTimer.Dispose();
                liveTimer.Dispose(); scanCancellation?.Dispose();
                typeMenu.Dispose();
            };
        }

        private Control BuildToolbar()
        {
            var query = new TableLayoutPanel { Dock = DockStyle.Top, Height = 42, ColumnCount = 3,
                RowCount = 1, Padding = new Padding(12, 6, 6, 5) };
            query.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            query.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 142));
            query.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80));
            search.Dock = DockStyle.Fill; search.Margin = new Padding(0, 5, 10, 0);
            search.PlaceholderText = "Search assets, paths or PathID…";
            type.Dock = find.Dock = DockStyle.Fill;
            query.Controls.Add(search, 0, 0); query.Controls.Add(type, 1, 0); query.Controls.Add(find, 2, 0);
            var actions = StudioUi.Row(open, showClips, register, allAssets, cancel);
            var exports = StudioUi.Row(exportType, exportSelected, export, clearSelection);
            var heading = new Label { Text = "ASSETS  /  " + Input.Label,
                Dock = DockStyle.Top, Height = 34, Padding = new Padding(12, 8, 12, 0), AutoEllipsis = true };
            var toolbar = StudioUi.Stack(DockStyle.Top, heading, query, actions, exports);
            // Apply() runs once after this tree is attached; preserve the heading's emphasis afterwards.
            toolbar.HandleCreated += (_, _) => { heading.Font = StudioUi.Strong; heading.ForeColor = StudioUi.Text; };
            return toolbar;
        }

        private void RetrieveRow(object sender, RetrieveVirtualItemEventArgs e)
        {
            // WinForms releases accessibility providers while destroying the
            // native list, which can still request a virtual row after FormClosed.
            if (closeRequested || catalog == null || restoringSelection)
            {
                e.Item = new ListViewItem(string.Empty);
                return;
            }
            if (rows.TryGetValue(e.ItemIndex, out var item))
            {
                e.Item = item;
                return;
            }
            var asset = catalog.Read(pageStart + e.ItemIndex);
            item = new ListViewItem(new[] { asset.Name, asset.Container, asset.Type.ToString(), asset.PathID.ToString(),
                asset.SerializedSize < 0 ? "—" : asset.SerializedSize.ToString(), asset.Source });
            item.ToolTipText = asset.Name + "\r\n" + asset.Container;
            if (rows.Count >= 128) rows.Clear();
            rows[e.ItemIndex] = item;
            e.Item = item;
        }

        private void RefreshList()
        {
            ClearPendingPreview();
            var counts = catalog?.GetCounts() ?? (Total: 0, Visible: 0);
            var count = counts.Visible;
            // WinForms accessibility providers retain a child per virtual row when
            // queried. Bound native rows too, rather than exposing millions at once.
            restoringSelection = true;
            list.BeginUpdate();
            try
            {
                list.VirtualListSize = 0;
                list.SelectedIndices.Clear();
                rows.Clear();
                pageRows = new int[Math.Min(PageSize, Math.Max(0, count - pageStart))];
                for (int i = 0; i < pageRows.Length; i++)
                {
                    pageRows[i] = catalog.Read(pageStart + i).Index;
                    if (selected.Length <= pageRows[i]) selected.Length = pageRows[i] + 1;
                }
                list.VirtualListSize = pageRows.Length;
                for (int i = 0; i < pageRows.Length; i++)
                    if (selected[pageRows[i]]) list.SelectedIndices.Add(i);
            }
            finally { restoringSelection = false; list.EndUpdate(); }
            list.Invalidate();
            firstPage.Enabled = previousPage.Enabled = pageStart > 0;
            nextPage.Enabled = lastPage.Enabled = (long)pageStart + PageSize < count;
            UpdatePageCaption();
            UpdateSelection();
        }

        private void UpdatePageCaption()
        {
            var counts = catalog?.GetCounts() ?? (Total: 0, Visible: 0);
            status.Text = $"{counts.Visible:N0} / {counts.Total:N0} assets. Page {pageStart / PageSize + 1:N0}/{Math.Max(1L, (counts.Visible + (long)PageSize - 1) / PageSize):N0}. Select an asset to preview it.";
        }

        private void ChangePage(int start)
        {
            if (busy || catalog == null || catalog.Count == 0) return;
            pageStart = Math.Clamp(start, 0, (catalog.Count - 1) / PageSize * PageSize);
            RefreshList();
        }

        private async Task Run(Func<CancellationToken, Task> action, bool isPreview = false, bool propagateErrors = false)
        {
            if (busy)
            {
                if(propagateErrors)throw new InvalidOperationException("다른 폴더 작업이 진행 중입니다.");
                return;
            }
            if (!isPreview) ClearPendingPreview();
            if (selected.Length < (catalog?.TotalCount ?? 0)) selected.Length = catalog.TotalCount;
            var restoreListFocus = isPreview && list.Focused;
            busy = true;
            idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
            previewRunning = isPreview;
            operation?.Dispose();
            operation = new CancellationTokenSource();
            parent.SetFolderOperation(this, true);
            search.Enabled = type.Enabled = find.Enabled = open.Enabled = export.Enabled = exportSelected.Enabled = clearSelection.Enabled = exportType.Enabled = false;
            register.Enabled = false;
            showClips.Enabled = false;
            allAssets.Enabled = false;
            cancel.Enabled = true;
            cancel.Text = "Cancel";
            firstPage.Enabled = previousPage.Enabled = nextPage.Enabled = lastPage.Enabled = false;
            try
            {
                using var pause = await FolderAssetCatalog.PauseScanningAsync(operation.Token);
                parent.ClearWorkspaceIssue();
                await action(operation.Token);
            }
            catch (OperationCanceledException) { status.Text = "Canceled."; if (propagateErrors) throw; }
            catch (Exception e)
            {
                status.Text = "Unable to complete the operation: " + e.Message;
                parent.ShowWorkspaceError(e, isPreview ? "프리뷰" : "에셋 작업");
                if (propagateErrors) throw;
            }
            finally
            {
                busy = false;
                idle.TrySetResult(true);
                previewRunning = false;
                parent.SetFolderOperation(this, false);
                UpdateLiveCatalog();
                UpdateControls();
                if (restoreListFocus && !closeRequested && parent.ContainsFocus) list.Focus();
                if (catalog != null && list.VirtualListSize > 0)
                {
                    firstPage.Enabled = previousPage.Enabled = pageStart > 0;
                    nextPage.Enabled = lastPage.Enabled = (long)pageStart + PageSize < catalog.Count;
                }
                if (closeRequested && !scanning) Close();
                else if (previewPending) previewTimer.Start();
            }
        }

        private Game ResolveGame()
        {
            if (Input.IsPetitPlanetFolder)
                return GameManager.GetGame(GameType.HYG_CB1);
            if (!Input.IsPgrFolder && requestedGame?.Type is not (GameType.PGR_CN_JP_TW or GameType.PGR_GLB_KR))
                return requestedGame ?? GameManager.GetGames().First(g => g.Type == GameType.Normal);
            if (Input.Paths.Length != 1 || !Directory.Exists(Input.Paths[0])) return requestedGame;
            var sample = PgrBundleProbe.FindKeySample(Directory.EnumerateFiles(folder, "*.uab", SearchOption.AllDirectories));
            if (sample == null) return requestedGame ?? GameManager.GetGame(GameType.Normal); // Loose audio folders need no bundle key probe.
            // Verify the key against a real bundle rather than relying on the install folder's language.
            var candidates = GameManager.GetGames().OfType<UnityCNGame>()
                .Where(g => g.DisplayName.StartsWith("Punishing Gray Raven", StringComparison.OrdinalIgnoreCase));
            if (requestedGame is UnityCNGame selected) candidates = new[] { selected }.Concat(candidates);
            foreach (var game in candidates.Distinct())
            {
                UnityCN.SetKey(game.Key);
                try
                {
                    using var source = new FileReader(sample);
                    using var reader = source.PreProcessing(game);
                    var bundle = new BundleFile(reader, game, 0);
                    foreach (var file in bundle.fileList) file.stream.Dispose();
                    return game;
                }
                catch (Exception e) when (e is not OutOfMemoryException) { }
            }
            throw new InvalidDataException("None of the configured PGR keys can read this folder.");
        }

        private Task Filter()
        {
            if (busy || catalog == null) return Task.CompletedTask;
            var text = search.Text;
            var selectedTypes = typeItems.Where(pair => pair.Value.Checked).Select(pair => pair.Key).ToArray();
            var includeSpine = spineType.Checked;
            var mask = includeSpine || selectedTypes.Length == 0 || selectedTypes.Any(t => t != ClassIDType.AnimationClip) ? null : compatibleClips;
            return Run(async token =>
            {
                restoringSelection = true;
                try { list.VirtualListSize = 0; pageRows = Array.Empty<int>(); rows.Clear(); }
                finally { restoringSelection = false; }
                pageStart = 0;
                status.Text = "Searching the folder...";
                try
                {
                    await Task.Run(() => catalog.FilterTypes(text, selectedTypes, token, assetMask: mask, includeSpineSkeletons: includeSpine), token);
                    compatibleClips = mask;
                    allAssets.Visible = mask != null;
                }
                finally { RefreshList(); }
            });
        }

        internal Task FindCompatibleClips(bool updateView = true)
        {
            if (busy || scanning || catalog == null || !parent.HasAnimationModel) return Task.CompletedTask;
            var skeleton = parent.GetAnimationSkeleton();
            var references = parent.AnimationReferences.ToArray();
            return Run(async token =>
            {
                restoringSelection = true;
                try { list.VirtualListSize = 0; pageRows = Array.Empty<int>(); rows.Clear(); }
                finally { restoringSelection = false; }
                status.Text = "클립 바인딩 검사 준비 중... 처음에는 원본 클립을 하나씩 읽고, 이후에는 디스크 캐시를 사용합니다.";
                var reports = new Progress<AnimationSearchProgress>(p =>
                {
                    progress.Value = p.Total == 0 ? 100 : (int)(p.Completed * 100L / p.Total);
                    status.Text = $"본 바인딩 검사 {p.Completed:N0}/{p.Total:N0}, 호환 {p.Matches:N0}, 캐시 {p.Cached:N0}, 읽기 실패 {p.Failed:N0}. Cancel로 중단할 수 있습니다.";
                });
                try
                {
                    var result = await Task.Run(() => catalog.FindCompatibleAnimations(skeleton, references, token, reports, updateView: false), token);
                    parent.SetCompatibleAnimationClips(this, result.Assets);
                    if (updateView)
                    {
                        compatibleClips = result.MatchingAssets;
                        search.Text = string.Empty;
                        spineType.Checked = false;
                        foreach (var pair in typeItems) pair.Value.Checked = pair.Key == ClassIDType.AnimationClip;
                        allAssets.Visible = true;
                        pageStart = 0;
                        await Task.Run(() => catalog.FilterTypes(string.Empty, new[] { ClassIDType.AnimationClip }, token, assetMask: compatibleClips), token);
                    }
                    RefreshList();
                    progress.Value = 100;
                    status.Text = $"본 경로 호환 클립 {result.Matches:N0}개 (검사 {result.Inspected:N0}, 캐시 {result.Cached:N0}, 읽기 실패 {result.Failed:N0}). All assets: 전체 목록.";
                }
                catch { RefreshList(); throw; }
            });
        }

        private Task Sort(int column)
        {
            if (busy || catalog == null) return Task.CompletedTask;
            var sortColumn = (CatalogSortColumn)column;
            var descending = catalog.SortColumn == sortColumn && !catalog.SortDescending;
            return Run(async token =>
            {
                // Hide native rows while the worker owns the disk view; otherwise
                // accessibility/paint callbacks can block the UI on the catalog lock.
                restoringSelection = true;
                try { list.VirtualListSize = 0; pageRows = Array.Empty<int>(); rows.Clear(); }
                finally { restoringSelection = false; }
                status.Text = $"Sorting all {catalog.Count:N0} matching assets by {ColumnTitles[column]}...";
                try
                {
                    await Task.Run(() => catalog.Sort(sortColumn, descending, token), token);
                    pageStart = 0;
                    for (int i = 0; i < list.Columns.Count; i++)
                        list.Columns[i].Text = ColumnTitles[i] + (i == column ? descending ? " ▼" : " ▲" : "");
                }
                finally { RefreshList(); }
            });
        }

        private void ClearPendingPreview()
        {
            previewTimer.Stop();
            previewPending = false;
        }

        private void UpdateSelection()
        {
            selection.Text = $"{selectedCount:N0} selected · {list.SelectedIndices.Count:N0} on this page · kept across pages/searches\r\nCtrl / Shift: multi-select    Ctrl+A: select page";
            clearSelection.Enabled = !busy && selectedCount > 0;
            exportSelected.Enabled = !busy && !scanning && selectedCount > 0;
            exportSelected.Text = selectedCount > 0 ? $"Export selected ({selectedCount:N0})…" : "Export selected…";
        }

        private void UpdateTypeCaption()
        {
            var chosen = typeItems.Where(pair => pair.Value.Checked).Select(pair => pair.Key).ToArray();
            var count = chosen.Length + (spineType.Checked ? 1 : 0);
            allTypes.Checked = count == 0;
            type.Text = count == 0 ? "All types \u25be" : count == 1 ? (spineType.Checked ? "Spine" : chosen[0].ToString()) + " \u25be" : $"{count} types \u25be";
        }

        private void SelectionChanged()
        {
            if (restoringSelection || closeRequested || catalog == null) return;
            var visibleSelection = new BitArray(pageRows.Length);
            foreach (int row in list.SelectedIndices)
                if ((uint)row < pageRows.Length) visibleSelection[row] = true;
            for (int i = 0; i < pageRows.Length; i++)
            {
                var index = pageRows[i];
                if (selected[index] == visibleSelection[i]) continue;
                selected[index] = visibleSelection[i];
                selectedCount += visibleSelection[i] ? 1 : -1;
            }
            UpdateSelection();
            QueuePreview();
        }

        private void QueuePreview()
        {
            if (closeRequested || catalog == null || (busy && !previewRunning)) return;
            ClearPendingPreview();
            // Keep one pending selection and one active reader. A canceled reader
            // must finish before the shared AssetsManager can be reused.
            if (previewRunning) operation?.Cancel();
            if (list.SelectedIndices.Count == 0) return;
            previewPending = true;
            previewTimer.Start();
        }

        private Task OpenSelected()
        {
            QueuePreview();
            return OpenPendingPreview(forceModel: true);
        }
        internal Task ReloadSpineInput()
        {
            if (busy || closeRequested || catalog == null || list.SelectedIndices.Count == 0) return Task.CompletedTask;
            int row = list.FocusedItem?.Selected == true ? list.FocusedItem.Index : list.SelectedIndices[list.SelectedIndices.Count - 1];
            return SpinePreviewLoader.IsCandidate(catalog.Read(pageStart + row)) ? OpenSelected() : Task.CompletedTask;
        }

        private async Task OpenPendingPreview(bool forceModel = false)
        {
            previewTimer.Stop();
            if (busy || closeRequested || !previewPending || list.SelectedIndices.Count == 0) return;
            // Read focus after the selection notification has finished, including
            // Ctrl/Shift ranges. Multiple selections still load only one preview.
            var focused = list.FocusedItem;
            var row = focused?.Selected == true ? focused.Index : list.SelectedIndices[list.SelectedIndices.Count - 1];
            var asset = catalog.Read(pageStart + row);
            previewPending = false;
            await Run(async token =>
            {
                status.Text = "Opening " + asset.Name;
                status.Text = await parent.OpenCatalogAssetAsync(catalog, asset, token);
                if (asset.Type == ClassIDType.Animator) parent.LoadSelectedAnimationModel();
            }, isPreview: true);
            if (asset.Type == ClassIDType.Animator && parent.HasAnimationModel && !previewPending && !closeRequested)
            {
                parent.SetAnimationBrowser(this);
                await FindCompatibleClips(false);
            }
        }

        internal async Task ExportAssets(ExportFilter filter, ExportType? requestedType = null, string destination = null)
        {
            if (busy || scanning || catalog == null) return;
            ClearPendingPreview();
            var selectionSnapshot = filter == ExportFilter.Selected ? new BitArray(selected) : null;
            var total = selectionSnapshot != null ? selectedCount : filter == ExportFilter.All ? catalog.TotalCount : catalog.Count;
            if (total == 0) return;
            using var dialog = new FolderBrowserDialog { Description = "Select export folder", UseDescriptionForTitle = true, SelectedPath = parent.LastExportDirectory };
            if (destination == null)
            {
                if (dialog.ShowDialog(parent) != DialogResult.OK) return;
                destination = dialog.SelectedPath;
            }
            var kind = requestedType ?? Enum.Parse<ExportType>((string)exportType.SelectedItem);
            await Run(async token =>
            {
                // No payload is loaded and no destination is created before confirmation.
                restoringSelection = true; list.VirtualListSize = 0;
                ExportReviewSummary summary;
                try
                {
                    status.Text = "내보내기 대상 확인 중…";
                    summary = await Task.Run(() => ExportReviewSummary.Read(catalog,
                        selectionSnapshot != null ? SelectedIndices(selectionSnapshot) : Enumerable.Range(0, total),
                        filter == ExportFilter.Filtered, token), token);
                }
                finally { restoringSelection = false; RefreshList(); }
                var animatorOnly = summary.IsAnimatorOnlyConvert(kind);
                if (!animatorOnly)
                {
                    using var review = new ExportReviewDialog(summary, destination, kind, filter.ToString());
                    if (review.ShowDialog(parent) != DialogResult.OK) { status.Text = "내보내기를 취소했습니다. 파일을 쓰지 않았습니다."; return; }
                }
                parent.LastExportDirectory = destination;
                Studio.Game = catalog.Game;
                if (kind == ExportType.Convert)
                {
                    string animatorSummary = null;
                    // The compatibility scan owns the catalog lock. Hide native rows so
                    // accessibility and painting cannot block the UI behind that lock.
                    restoringSelection = true;
                    list.VirtualListSize = 0;
                    try
                    {
                        var animators = await Task.Run(() =>
                        {
                            var found = new List<CatalogAsset>();
                            var indices = selectionSnapshot != null ? SelectedIndices(selectionSnapshot) : Enumerable.Range(0, total);
                            foreach (var index in indices)
                            {
                                token.ThrowIfCancellationRequested();
                                var entry = catalog.Read(index, filtered: filter == ExportFilter.Filtered);
                                if (entry.Type == ClassIDType.Animator) found.Add(entry);
                            }
                            return found;
                        }, token);
                        foreach (var animator in animators)
                        {
                            token.ThrowIfCancellationRequested();
                            using var clips = new AnimatorExportDialog(catalog, animator, destination, token);
                            clips.ShowDialog(parent);
                            animatorSummary = clips.Summary;
                        }
                    }
                    finally { restoringSelection = false; RefreshList(); }
                    // Preserve the Animator dialog's actual saved/skipped/canceled result.
                    // Do not replace it with "processed 1 asset", which excludes its clips.
                    if (animatorOnly)
                    {
                        status.Text = animatorSummary ?? "내보낼 Animator가 없습니다.";
                        progress.Value = 100;
                        parent.StatusStripUpdate(status.Text);
                        return;
                    }
                }
                var reports = new Progress<int>(n =>
                {
                    progress.Value = (int)(n * 100L / total);
                    status.Text = $"Processed {n:N0}/{total:N0} catalog entries.";
                });
                await Task.Run(async () =>
                {
                    CatalogAssetSession session = null;
                    var batch = new List<AssetItem>(128);
                    var lastSource = string.Empty;
                    var processed = 0;
                    async Task Flush()
                    {
                        if (batch.Count == 0) return;
                        await Studio.ExportAssets(destination, batch, kind, openAfterExport: false, token);
                        batch.Clear();
                        session?.Dispose();
                        session = null;
                        ((IProgress<int>)reports).Report(processed);
                    }
                    try
                    {
                        var indices = selectionSnapshot != null ? SelectedIndices(selectionSnapshot) : Enumerable.Range(0, total);
                        foreach (var index in indices)
                        {
                            token.ThrowIfCancellationRequested();
                            var entry = catalog.Read(index, filtered: filter == ExportFilter.Filtered);
                            if (kind == ExportType.Convert && entry.Type == ClassIDType.Animator) { processed++; continue; }
                            if (entry.Source != lastSource || batch.Count == 128) await Flush();
                            lastSource = entry.Source;
                            if (entry.IsExternal)
                            {
                                batch.Add(new AssetItem(entry.Name, entry.Type, entry.Source, entry.SerializedSize, entry.Container));
                                processed++; continue;
                            }
                            session ??= new CatalogAssetSession(catalog);
                            var obj = session.Load(entry, token);
                            if (obj.m_PathID != entry.PathID || obj.type != entry.Type)
                                throw new InvalidDataException("선택한 카탈로그 에셋과 실제 로드한 에셋의 식별자가 다릅니다. 폴더를 다시 열어 주세요.");
                            Logger.Info($"Export catalog [{kind}]: {entry.Name} ({entry.Type}, {entry.PathID}) -> {obj.Name}");
                            batch.Add(new AssetItem(obj) { Text = entry.Name, Container = entry.Container });
                            processed++;
                        }
                        await Flush();
                    }
                    finally { session?.Dispose(); }
                }, token);
                status.Text = $"Finished processing {total:N0} {(filter == ExportFilter.Selected ? "selected" : "matching")} assets.";
                progress.Value = 100;
                parent.StatusStripUpdate(status.Text);
            });
        }

        internal async Task RegisterSelectedAnimators()
        {
            var snapshot = new BitArray(selected);
            ClearPendingPreview();
            if (!await Ready) throw new InvalidOperationException("원본 폴더 스캔을 완료하지 못했습니다.");
            await WaitForIdleAsync();
            var entries = SelectedIndices(snapshot).Select(i => catalog.Read(i, false)).Where(a => a.Type == ClassIDType.Animator).ToArray();
            if (entries.Length == 0) throw new InvalidOperationException("폴더 목록에서 등록할 Animator를 먼저 선택하세요. 선택한 항목에 Animator가 없습니다.");
            parent.RegisterAnimators(Input, catalog.Game, entries);
        }

        private CatalogAsset ResolveRegistered(RegisteredAnimator registered, CancellationToken token)
        {
            var saved = registered.Asset;
            bool Same(CatalogAsset e) => e.Type == ClassIDType.Animator && e.PathID == saved.PathID &&
                string.Equals(e.Source, saved.Source, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(e.SerializedFileName, saved.SerializedFileName, StringComparison.OrdinalIgnoreCase);
            if ((uint)saved.Index < catalog.TotalCount)
            {
                var candidate = catalog.Read(saved.Index, false);
                if (Same(candidate)) return candidate;
            }
            return catalog.FindAssets(Same, 1, token).FirstOrDefault()
                ?? throw new InvalidDataException("등록한 Animator가 원본 폴더에 없습니다. 게임 업데이트 후에는 다시 등록하세요.");
        }

        internal async Task PreviewRegistered(RegisteredAnimator registered)
        {
            await Run(async token =>
        {
            restoringSelection = true; list.VirtualListSize = 0;
            try
            {
                var entry = await Task.Run(() => ResolveRegistered(registered, token), token);
                Logger.Info($"Animator Library opening: {entry.Name}; {entry.SerializedFileName}; PathID={entry.PathID}");
                status.Text = await parent.OpenCatalogAssetAsync(catalog, entry, token);
                parent.LoadSelectedAnimationModel();
                if(!parent.HasAnimationModel)throw new InvalidDataException($"{entry.Name}: 프리뷰할 메시를 불러오지 못했습니다. 이 Animator에 메시가 없거나 필요한 참조를 읽을 수 없습니다.");
                Logger.Info("Animator Library preview ready: "+entry.Name);
            }
            finally { restoringSelection = false; RefreshList(); }
            }, isPreview: true, propagateErrors: true);
            parent.SetAnimationBrowser(this);
            await FindCompatibleClips(false);
        }

        internal Task PlayCompatibleClip(CatalogAsset entry) => Run(async token =>
        {
            status.Text = await parent.OpenCatalogAssetAsync(catalog, entry, token);
        }, isPreview: true);

        internal Task ExportRegistered(RegisteredAnimator registered, string directory) => Run(async token =>
        {
            restoringSelection = true; list.VirtualListSize = 0;
            try
            {
                var entry = await Task.Run(() => ResolveRegistered(registered, token), token);
                using var dialog = new AnimatorExportDialog(catalog, entry, directory, token);
                dialog.ShowDialog(parent);
                status.Text = dialog.Summary;
            }
            finally { restoringSelection = false; RefreshList(); }
        }, propagateErrors: true);

        private static IEnumerable<int> SelectedIndices(BitArray snapshot)
        {
            for (int i = 0; i < snapshot.Length; i++)
                if (snapshot[i]) yield return i;
        }
    }
}
