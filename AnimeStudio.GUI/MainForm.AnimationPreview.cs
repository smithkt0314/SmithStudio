using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AnimeStudio.GUI
{
    partial class MainForm
    {
        private ModelConverter animationModel;
        private ModelAnimationPlayer animationPlayer;
        private string animationModelName;
        private readonly List<CatalogAssetReference> animationReferences = new();
        private readonly System.Windows.Forms.Timer animationTimer = new() { Interval = 33 };
        private readonly Stopwatch animationClock = new();
        private FlowLayoutPanel animationPanel;
        private readonly System.Windows.Forms.Button animationPlay = new() { Text = "Play", AutoSize = true, Enabled = false };
        private readonly System.Windows.Forms.Button animationStop = new() { Text = "Stop", AutoSize = true, Enabled = false };
        private readonly CheckBox animationLoop = new() { Text = "Loop", Checked = true, AutoSize = true };
        private readonly NumericUpDown animationSpeed = new() { Minimum = 0.1m, Maximum = 4, DecimalPlaces = 1, Increment = 0.1m, Value = 1, Width = 60 };
        private readonly TrackBar animationTime = new() { Minimum = 0, Maximum = 10000, TickStyle = TickStyle.None, Width = 220, Height = 30, Enabled = false };
        private readonly Label animationCaption = new() { AutoSize = true, MaximumSize = new System.Drawing.Size(550, 0) };
        private readonly Label animationTimeLabel = new() { AutoSize = true, Text = "0.00 / 0.00 s" };
        private readonly Button animationFindClips = new() { Text = "Find clips", AutoSize = true };
        private FolderBrowser animationBrowser;
        private float animationSeconds;
        private bool animationScrubbing, resumeAfterScrub;
        private int previewPositionBuffer, previewNormalBuffer, previewTangentBuffer;

        internal bool HasAnimationModel => animationModel != null;
        internal bool CanShowAnimationClips => HasAnimationModel || lastSelectedItem?.Asset is Animator;
        internal IReadOnlyCollection<CatalogAssetReference> AnimationReferences => animationReferences;
        internal AnimationSkeleton GetAnimationSkeleton() => animationModel.CreatePreviewSkeleton(animationModelName);

        internal void LoadSelectedAnimationModel()
        {
            if (HasAnimationModel || lastSelectedItem?.Asset is not Animator animator) return;
            textPreviewBox.Visible = fontPreviewBox.Visible = FMODpanel.Visible = assetInfoLabel.Visible = false;
            previewPanel.BackgroundImage = null;
            try
            {
                PreviewAnimator(animator);
                if (previewCatalog?.IsComplete == false && catalogPreview?.UnresolvedDependencies.Count > 0)
                    throw new System.IO.InvalidDataException("이 Animator의 참조 파일이 아직 스캔되지 않았습니다. 스캔이 더 진행된 뒤 다시 선택하세요.");
            }
            catch { ResetForm(keepFolderBrowser: true); throw; }
        }

        private void InitializeAnimationPreview()
        {
            animationPanel = new FlowLayoutPanel { Name = "animationPlayback", Dock = DockStyle.Bottom,
                AutoSize = true, WrapContents = true, Visible = false, Padding = new Padding(4) };
            animationPanel.Controls.AddRange(new Control[] { animationCaption, animationPlay, animationStop,
                animationLoop, new Label { Text = "Speed", AutoSize = true }, animationSpeed, animationTime, animationTimeLabel });
            animationPanel.SetFlowBreak(animationCaption, true);
            animationPanel.SetFlowBreak(animationTimeLabel, true);
            animationFindClips.Click += async (_, _) => { if (animationBrowser != null) await animationBrowser.FindCompatibleClips(false); };
            InitializeAnimationClipList();
            InitializeMaterialControls();
            previewPanel.SizeChanged += (_, _) => animationCaption.MaximumSize = new System.Drawing.Size(Math.Max(100, previewPanel.ClientSize.Width - 20), 0);
            animationCaption.MaximumSize = new System.Drawing.Size(Math.Max(100, previewPanel.ClientSize.Width - 20), 0);
            previewPanel.Controls.Add(animationPanel);
            // Reserve the bottom strip before DockStyle.Fill sizes the GL viewport.
            animationPanel.SendToBack();
            animationPlay.Click += (_, _) =>
            {
                if (animationTimer.Enabled) PauseAnimation();
                else
                {
                    if (animationPlayer?.Duration > 0 && animationSeconds >= animationPlayer.Duration) animationSeconds = 0;
                    ResumeAnimation();
                }
            };
            animationStop.Click += (_, _) => { PauseAnimation(); animationSeconds = 0; UpdateAnimationFrame(); };
            animationTime.MouseDown += (_, _) =>
            {
                resumeAfterScrub = animationTimer.Enabled;
                PauseAnimation(); animationScrubbing = true;
            };
            animationTime.Scroll += (_, _) =>
            {
                animationSeconds = animationTime.Value / 10000f * (animationPlayer?.Duration ?? 0);
                animationClock.Restart();
                UpdateAnimationFrame();
            };
            animationTime.MouseUp += (_, _) => { animationScrubbing = false; if (resumeAfterScrub) ResumeAnimation(); };
            animationTimer.Tick += (_, _) =>
            {
                if (animationPlayer == null || WindowState == FormWindowState.Minimized || !glControl.Visible || tabControl2.SelectedIndex != 0 || !tabControl2.Enabled)
                { animationClock.Restart(); return; }
                animationSeconds += (float)animationClock.Elapsed.TotalSeconds * (float)animationSpeed.Value;
                animationClock.Restart();
                if (animationSeconds >= animationPlayer.Duration)
                {
                    if (animationLoop.Checked && animationPlayer.Duration > 0) animationSeconds %= animationPlayer.Duration;
                    else { animationSeconds = animationPlayer.Duration; PauseAnimation(); }
                }
                UpdateAnimationFrame();
            };
            FormClosed += (_, _) => { animationTimer.Dispose(); animationClipTimer.Dispose(); };
        }

        private void PauseAnimation()
        {
            animationTimer.Stop(); animationClock.Reset(); animationPlay.Text = "Play";
        }

        private void ResumeAnimation()
        {
            if (animationPlayer?.ClipName == null || animationPlayer.Duration <= 0) return;
            animationClock.Restart(); animationTimer.Start(); animationPlay.Text = "Pause";
        }

        private void ClearAnimationPreview()
        {
            PauseAnimation();
            animationPlayer = null; animationModel = null; animationModelName = null;
            animationReferences.Clear(); animationSeconds = 0;
            ClearAnimationClipList(); animationBrowser = null;
            animationScrubbing = resumeAfterScrub = false;
            animationTime.Value = 0;
            animationTimeLabel.Text = "0.00 / 0.00 s";
            if (animationPanel != null) animationPanel.Visible = false;
            animationPlay.Enabled = animationStop.Enabled = animationTime.Enabled = false;
            morphChannel.Items.Clear();
            UpdateMorphControls();
        }

        private void PinAnimationModel(ModelConverter model, Animator animator)
        {
            ClearAnimationPreview();
            if (!model.MeshList.Any(mesh => mesh.VertexList.Count > 0)) return;
            animationModelName = animator.m_GameObject.TryGet(out var go) ? go.m_Name : "Animator";
            try { animationReferences.AddRange(AnimatorClipReferences.Read(animator)); }
            catch (Exception e) { Logger.Warning("Unable to read Animator clip references: " + e.Message); }
            model.DetachPreviewSources();
            var player = new ModelAnimationPlayer(model, model.AllowPartialAnimationTracks);
            animationModel = model;
            animationPlayer = player;
            morphChannel.Items.AddRange(player.MorphChannels.Cast<object>().ToArray());
            if (morphChannel.Items.Count > 0) morphChannel.SelectedIndex = 0;
            UpdateMorphControls();
            animationPanel.Visible = true;
            animationClipPane.Visible = animationClipSplitter.Visible = true;
            animationCaption.Text = $"Animator: {animationModelName} · 호환 애니메이션을 찾는 중...";
        }

        internal void SetAnimationBrowser(FolderBrowser browser) => animationBrowser = browser;
        internal bool IsAnimationBrowser(FolderBrowser browser) => ReferenceEquals(animationBrowser, browser);

        internal void SetCompatibleAnimationClips(FolderBrowser browser, IReadOnlyList<CatalogAsset> clips)
        {
            animationBrowser = browser;
            compatibleAnimationClips = clips.DistinctBy(c => (c.SerializedFileName, c.PathID))
                .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToArray();
            RefreshAnimationClipList();
            animationCaption.Text = $"Animator: {animationModelName} · 호환 클립 {compatibleAnimationClips.Length:N0}개. 오른쪽 목록에서 선택하면 재생합니다.";
        }

        private async Task<string> PlayCatalogAnimationAsync(FolderAssetCatalog catalog, CatalogAsset entry, CancellationToken token)
        {
            PauseAnimation();
            var converter = animationModel;
            var skeleton = GetAnimationSkeleton();
            var linked = animationReferences.Any(r => r.PathID == entry.PathID &&
                string.Equals(r.SerializedFileName, entry.SerializedFileName, StringComparison.OrdinalIgnoreCase));
            // Independent parser: switching clips cannot clear the pinned model.
            var animation = await Task.Run(() =>
            {
                using var session = new CatalogAssetSession(catalog);
                if (!skeleton.Matches(session.ReadAnimationBindings(entry, token), entry.Name, entry.Container, linked)) return null;
                var clip = (AnimationClip)session.Load(entry, token);
                token.ThrowIfCancellationRequested();
                var result = converter.ConvertPreviewAnimation(clip);
                token.ThrowIfCancellationRequested();
                return result;
            }, token);
            token.ThrowIfCancellationRequested();
            if (animation == null)
            {
                var message = $"재생 불가: {entry.Name} → {animationModelName}. 본 경로 또는 캐릭터 소속이 일치하지 않습니다. Show clips에서 호환 클립을 선택하세요.";
                animationCaption.Text = message;
                StatusStripUpdate(message);
                return message;
            }
            return ActivateAnimation(animation);
        }

        private string ActivateAnimation(ImportedKeyframedAnimation animation)
        {
            if (!animationPlayer.TrySetAnimation(animation, out var reason))
            {
                var message = $"재생 불가: {animation.Name} → {animationModelName}. {reason}"
                    + " Show clips로 호환 클립을 검색할 수 있습니다.";
                animationCaption.Text = message;
                StatusStripUpdate(message);
                return message;
            }
            animationSeconds = 0;
            FrameAnimationClip();
            textPreviewBox.Visible = fontPreviewBox.Visible = FMODpanel.Visible = assetInfoLabel.Visible = false;
            previewPanel.BackgroundImage = null;
            tabControl2.SelectedIndex = 0;
            glControl.Visible = animationPanel.Visible = true;
            animationPanel.SendToBack();
            animationPlay.Enabled = animationStop.Enabled = animationTime.Enabled = true;
            animationCaption.Text = $"{animationModelName} / {animation.Name} — {animationPlayer.MatchedTracks} bound tracks"
                + $", {animationPlayer.MatchedMorphTracks} morph curves"
                + (animationPlayer.UnmatchedTracks > 0 ? $", {animationPlayer.UnmatchedTracks} unmatched" : "")
                + (animationPlayer.DuplicatePaths > 0 ? $", {animationPlayer.DuplicatePaths} duplicate paths (first match)" : "");
            UpdateAnimationFrame();
            ResumeAnimation();
            StatusStripUpdate(animationCaption.Text);
            return animationCaption.Text;
        }

        private void FrameAnimationClip()
        {
            if(previewCameraActive)return;
            if(HasLobbyCamera){ApplyLobbyCamera();return;}
            // Frame the trajectory once instead of following the current pose
            // every tick. Cap sampling work for large meshes; no pose copies.
            var min = new System.Numerics.Vector3(float.PositiveInfinity);
            var max = new System.Numerics.Vector3(float.NegativeInfinity);
            var samples = Math.Clamp(1000000 / Math.Max(1, animationPlayer.Positions.Length), 2, 32);
            for (int sample = 0; sample <= samples; sample++)
            {
                animationPlayer.Sample(animationPlayer.Duration * sample / samples);
                foreach (var vertex in animationPlayer.Positions)
                {
                    min = System.Numerics.Vector3.Min(min, vertex);
                    max = System.Numerics.Vector3.Max(max, vertex);
                }
            }
            var center = (min + max) / 2;
            modelMatrixData = Matrix4.CreateTranslation(-center.X, -center.Y, -center.Z)
                * Matrix4.CreateScale(2f / Math.Max(1e-5f, (max - min).Length()));
        }

        private void UpdateAnimationFrame()
        {
            if (animationPlayer == null) return;
            animationPlayer.Sample(animationSeconds);
            CopyAnimationVertices();
            if (!glControlLoaded || vao == 0) return;
            glControl.MakeCurrent();
            GL.BindBuffer(BufferTarget.ArrayBuffer, previewPositionBuffer);
            GL.BufferSubData(BufferTarget.ArrayBuffer, IntPtr.Zero, (IntPtr)(vertexData.Length * OpenTK.Mathematics.Vector3.SizeInBytes), vertexData);
            GL.BindBuffer(BufferTarget.ArrayBuffer, previewNormalBuffer);
            GL.BufferSubData(BufferTarget.ArrayBuffer, IntPtr.Zero, (IntPtr)(normalData.Length * OpenTK.Mathematics.Vector3.SizeInBytes), normalData);
            if (previewTangentBuffer != 0 && materialTangents != null)
            {
                GL.BindBuffer(BufferTarget.ArrayBuffer, previewTangentBuffer);
                GL.BufferSubData(BufferTarget.ArrayBuffer, IntPtr.Zero, (IntPtr)(materialTangents.Length * OpenTK.Mathematics.Vector4.SizeInBytes), materialTangents);
            }
            GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
            if (!animationScrubbing) animationTime.Value = animationPlayer.Duration <= 0 ? 0
                : Math.Clamp((int)(animationSeconds / animationPlayer.Duration * 10000), 0, 10000);
            animationTimeLabel.Text = $"{animationSeconds:F2} / {animationPlayer.Duration:F2} s";
            if (!morphWeight.Focused) UpdateMorphControls();
            glControl.Invalidate();
        }

        private void CopyAnimationVertices()
        {
            for (int i = 0; i < vertexData.Length; i++)
            {
                var p = animationPlayer.Positions[i]; var n = animationPlayer.Normals[i];
                vertexData[i] = new OpenTK.Mathematics.Vector3(p.X, p.Y, p.Z);
                normalData[i] = normal2Data[i] = new OpenTK.Mathematics.Vector3(n.X, n.Y, n.Z);
                if (materialTangents != null && animationPlayer.Tangents != null)
                {
                    var t = animationPlayer.Tangents[i]; materialTangents[i] = new(t.X, t.Y, t.Z, t.W);
                }
            }
        }
    }
}
