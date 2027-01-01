using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AnimeStudio.GUI
{
    internal sealed partial class FolderBrowser
    {
        private readonly Label scanStatus = new() { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(5), Visible = false };
        private readonly System.Windows.Forms.Timer liveTimer = new() { Interval = 500 };
        private CancellationTokenSource scanCancellation;
        private bool scanning;
        private CatalogProgress scanProgress;
        private int displayedTotal;

        private async Task Build()
        {
            var watch = Stopwatch.StartNew();
            scanning = true;
            parent.SetFolderOperation(this, false);
            scanCancellation = new CancellationTokenSource();
            var token = scanCancellation.Token;
            scanStatus.Visible = true;
            scanStatus.Text = "폴더 확인 중. 완료된 에셋부터 검색·프리뷰할 수 있습니다.";
            UpdateControls(); liveTimer.Start();
            AssetMapStream map = null;
            var sources = Input.Paths;
            try
            {
                var game = await Task.Run(async () =>
                {
                    using var access = await FolderAssetCatalog.PauseScanningAsync(token);
                    if (Input.CabMapPath != null)
                    {
                        if (!AssetsHelper.LoadCABMap(Input.CabMapPath, requestedGame?.Type)) throw new InvalidDataException("CAB Map을 읽지 못했습니다.");
                        sources = AssetsHelper.GetCABSources(Input.SourceRoot);
                    }
                    if (Input.MapPath == null) return ResolveGame();
                    map = new AssetMapStream(Input.MapPath, token);
                    return requestedGame?.Type == map.GameType ? requestedGame
                        : GameManager.GetGames().FirstOrDefault(g => g.Type == map.GameType)
                            ?? throw new InvalidDataException("이 Asset Map의 게임 파서를 찾을 수 없습니다: " + map.GameType);
                }, token);
                parent.SetCatalogGame(game);
                catalog = new FolderAssetCatalog(game) { UnityVersion = Input.UnityVersion ?? string.Empty };
                var reports = new Progress<CatalogProgress>(p =>
                {
                    if (!IsDisposed && scanning) scanProgress = p;
                });
                var cacheDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AnimeStudio", "FolderCatalog-v1");
                await Task.Run(() =>
                {
                    if (map != null) catalog.BuildMap(map, token, reports, Input.SourceRoot, cacheDirectory);
                    else if (Input.Entries != null) catalog.BuildEntries(Input.Entries, Path.GetDirectoryName(Path.GetFullPath(Input.Location)), token, reports, cacheDirectory: cacheDirectory);
                    else catalog.BuildSources(sources, Properties.Settings.Default.displayAll, token, reports, cacheDirectory,
                        Properties.Settings.Default.enableResolveDependencies);
                }, token);
                scanStatus.Text = $"스캔 완료 {watch.Elapsed.TotalSeconds:N1}s · {catalog.CachedFiles:N0} cached, {catalog.ScannedFiles:N0} scanned, {catalog.FailedFiles:N0} failed.";
                if (game.Type == GameType.HYG_CB1 && catalog.TotalCount > 0)
                {
                    scanStatus.Text = $"Petit Planet · {catalog.TotalCount:N0}개 에셋 · {watch.Elapsed.TotalSeconds:N1}s · 읽기 실패 {catalog.FailedFiles:N0}개";
                    if (catalog.FailedFiles > 0)
                        parent.ShowWorkspaceNotice($"Petit Planet · 에셋 {catalog.TotalCount:N0}개 등록 · 파일 {catalog.FailedFiles:N0}개 읽기 실패",
                            "모델과 텍스처만 보려면 StreamingAssets 안의 AssetBundle\\blocks 폴더를 여세요. 개별 파일의 오류는 로그에서 확인할 수 있습니다.");
                }
                else if (game.Type == GameType.YiRenZhiXia && catalog.Types.Contains(ClassIDType.AssetBundle))
                    parent.ShowWorkspaceNotice($"YiRenZhiXia · 번들 목록 로드 완료 · 읽기 실패 {catalog.FailedFiles:N0}개",
                        "AssetBundle은 Container에서 원래 이름을 검색하고 Raw로 저장할 수 있습니다. 읽힌 내부 에셋은 별도 행으로 표시됩니다. 패키지 행만 있으면 내부 객체를 읽지 못한 상태입니다. 개별 오류는 로그에서 확인하세요.");
                else if (catalog.FailedFiles > 0)
                    parent.ShowWorkspaceNotice($"파일 {catalog.FailedFiles:N0}개를 읽지 못했습니다.",
                        "완료된 에셋은 사용할 수 있습니다. 게임 프로필·키·오디오 확장자 설정을 확인하세요. 업데이트된 게임은 Map을 다시 빌드하고, 개별 실패 원인은 로그에서 확인하세요.");
            }
            catch (OperationCanceledException)
            {
                scanStatus.Text = $"스캔 중단 · 완료된 {catalog?.TotalCount ?? 0:N0}개 에셋은 계속 사용할 수 있습니다. 폴더를 다시 열면 이어 읽습니다.";
            }
            catch (Exception e)
            {
                scanStatus.Text = "스캔 실패: " + e.Message + " · 완료된 항목은 유지됩니다.";
                parent.ShowWorkspaceError(e, "폴더 스캔");
            }
            finally
            {
                map?.Dispose();
                scanning = false; liveTimer.Stop();
                if (busy) await idle.Task;
                if (!IsDisposed)
                {
                    UpdateLiveCatalog(); UpdateControls();
                    parent.SetFolderOperation(this, busy);
                    if (catalog?.IsComplete == true) progress.Value = 100;
                    ready.TrySetResult(catalog?.TotalCount > 0);
                    if (closeRequested) Close();
                    else if (catalog?.IsComplete == true && parent.HasAnimationModel && parent.IsAnimationBrowser(this))
                        await FindCompatibleClips(false);
                }
            }
        }

        private void UpdateControls()
        {
            var available = catalog?.TotalCount > 0;
            search.Enabled = type.Enabled = find.Enabled = open.Enabled = !busy && available;
            export.Enabled = exportType.Enabled = register.Enabled = !busy && !scanning && available;
            showClips.Enabled = !busy && !scanning && parent.CanShowAnimationClips && typeItems.ContainsKey(ClassIDType.AnimationClip);
            allAssets.Enabled = !busy;
            cancel.Enabled = busy || scanning;
            cancel.Text = busy ? "Cancel" : "Stop scan";
            UpdateSelection();
        }

        private void UpdateLiveCatalog()
        {
            if (IsDisposed || closeRequested || busy) return;
            if (catalog != null)
            {
                var counts = catalog.GetCounts();
                var total = counts.Total;
                if (selected.Length < total) selected.Length = total;
                foreach (var entry in catalog.Types.OrderBy(t => t.ToString()))
                {
                    if (typeItems.ContainsKey(entry)) continue;
                    var item = new ToolStripMenuItem(entry.ToString()) { CheckOnClick = true };
                    item.CheckedChanged += (_, _) => UpdateTypeCaption();
                    typeItems.Add(entry, item);
                    typeMenu.Items.Insert(typeMenu.Items.IndexOf(spineType), item);
                }
                if (displayedTotal != total)
                {
                    if (selectedCount == 0 && !parent.HasAnimationModel) parent.SetCatalogTitle(total);
                    displayedTotal = total;
                    var visible = Math.Min(PageSize, Math.Max(0, counts.Visible - pageStart));
                    // Existing page addresses are immutable. Avoid clearing selection/
                    // queued previews whenever another file finishes scanning.
                    if (visible != pageRows.Length) RefreshList();
                    else if (status.Text.EndsWith("Select an asset to preview it.")) UpdatePageCaption();
                    firstPage.Enabled = previousPage.Enabled = pageStart > 0;
                    nextPage.Enabled = lastPage.Enabled = (long)pageStart + PageSize < catalog.Count;
                }
            }
            if (scanning && scanProgress is { } p)
            {
                progress.Value = p.TotalFiles == 0 ? 0 : (int)(p.CompletedFiles * 100L / p.TotalFiles);
                scanStatus.Text = $"스캔 {p.CompletedFiles:N0}/{p.TotalFiles:N0} 파일 · {catalog?.TotalCount ?? p.Assets:N0} 에셋 · {p.CachedFiles:N0} cached · {p.FailedFiles:N0} failed. 검색·정렬은 현재 완료 목록 기준이며 Search로 갱신합니다.";
            }
            UpdateControls();
        }
    }
}
