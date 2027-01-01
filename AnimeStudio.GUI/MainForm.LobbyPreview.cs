using System;
using System.Linq;
using System.Windows.Forms;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using V3=OpenTK.Mathematics.Vector3;

namespace AnimeStudio.GUI
{
    partial class MainForm
    {
        private PreviewEnvironment previewEnvironment;
        private LobbyPreviewRenderer lobbyRenderer;
        private bool drawingLobbyFrame;
        private LobbySceneRenderer lobbySceneRenderer;
        private float lobbyFloorHeight;
        private readonly ComboBox lobbyLighting = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
        private readonly CheckBox lobbyShadows = new() { Text = "Shadows", Checked = true, AutoSize = true };
        private readonly CheckBox lobbyPost = new() { Text = "Game post FX", Checked = true, AutoSize = true };
        private readonly CheckBox lobbyBackground = new() { Text = "Lobby background", Checked = true, AutoSize = true };
        private readonly CheckBox lobbyFloor = new() { Text = "Floor", Checked = true, AutoSize = true };
        private readonly CheckBox lobbyOriginalCamera = new() { Text = "Original camera", Checked = true, AutoSize = true };
        private readonly ComboBox lobbyCamera = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 190 };
        private readonly NumericUpDown lobbyActorX = new(){Minimum=-100,Maximum=100,DecimalPlaces=2,Increment=.1m,Width=65};
        private readonly NumericUpDown lobbyActorY = new(){Minimum=-100,Maximum=100,DecimalPlaces=2,Increment=.1m,Width=65};
        private readonly NumericUpDown lobbyActorZ = new(){Minimum=-100,Maximum=100,DecimalPlaces=2,Increment=.1m,Width=65};
        private bool HasLobbyCamera => lobbyOriginalCamera.Checked && lobbyCamera.SelectedItem is PreviewLobbyCamera;

        private void InitializeLobbyControls()
        {
            animationPanel.Controls.AddRange(new Control[] { new Label { Text = "Lobby lighting", AutoSize = true }, lobbyLighting, lobbyShadows, lobbyPost });
            animationPanel.Controls.AddRange(new Control[] { lobbyBackground,lobbyFloor,lobbyOriginalCamera,lobbyCamera });
            animationPanel.Controls.AddRange(new Control[]{new Label{Text="Actor XYZ (m)",AutoSize=true},lobbyActorX,lobbyActorY,lobbyActorZ});
            foreach(var control in new[]{lobbyActorX,lobbyActorY,lobbyActorZ})control.ValueChanged+=(_,_)=>{if(HasLobbyCamera)ApplyLobbyCamera();else if(previewCameraActive)ApplyLobbyActorPlacement();glControl.Invalidate();};
            lobbyLighting.SelectedIndexChanged += (_,_) => glControl.Invalidate();
            lobbyShadows.CheckedChanged += (_,_) => glControl.Invalidate();
            lobbyPost.CheckedChanged += (_,_) => glControl.Invalidate();
            lobbyBackground.CheckedChanged += (_,_) => glControl.Invalidate();
            lobbyFloor.CheckedChanged += (_,_) => glControl.Invalidate();
            lobbyCamera.SelectedIndexChanged += (_,_) => { if(HasLobbyCamera)ApplyLobbyCamera();glControl.Invalidate(); };
            lobbyOriginalCamera.CheckedChanged += (_,_) =>
            {
                if(changingPreviewCamera)return;
                ResetPreviewCamera();
                if(HasLobbyCamera)ApplyLobbyCamera();
                else if(animationPlayer!=null)
                {
                    viewMatrixData=Matrix4.CreateRotationY(-MathF.PI/4)*Matrix4.CreateRotationX(-MathF.PI/6);
                    if(animationPlayer.ClipName!=null)FrameAnimationClip();
                    else if(vertexData?.Length>0){var min=vertexData.Aggregate(V3.ComponentMin);var max=vertexData.Aggregate(V3.ComponentMax);modelMatrixData=Matrix4.CreateTranslation(-(min+max)/2)*Matrix4.CreateScale(2f/Math.Max(.001f,(max-min).Length));}
                    ChangeGLSize(glControl.ClientSize);
                }
                glControl.Invalidate();
            };
        }
        private void PrepareLobbyPreview()
        {
            lobbyLighting.Items.Clear();lobbyLighting.Items.Add("Preview light");
            if (previewEnvironment != null) lobbyLighting.Items.AddRange(previewEnvironment.Lighting.Cast<object>().ToArray());
            lobbyLighting.SelectedIndex = lobbyLighting.Items.Count > 1 ? 1 : 0;
            var spawn=previewEnvironment?.Scene?.CharacterPosition??Vector3.Zero;
            lobbyActorX.Value=(decimal)spawn.X;lobbyActorY.Value=(decimal)spawn.Y;lobbyActorZ.Value=(decimal)spawn.Z;
            lobbyCamera.Items.Clear();
            if(previewEnvironment?.Scene!=null)lobbyCamera.Items.AddRange(previewEnvironment.Scene.Cameras.Cast<object>().ToArray());
            if(lobbyCamera.Items.Count>0)lobbyCamera.SelectedIndex=0;
            lobbyOriginalCamera.Enabled=lobbyCamera.Enabled=lobbyCamera.Items.Count>0;
            if (!materialDraws.Any(d => d.Original != null)) return;
            try { lobbyRenderer = new LobbyPreviewRenderer(previewEnvironment); }
            catch(Exception e) when(e is not OutOfMemoryException) { Logger.Warning("Lobby renderer: " + e.Message); }
            lobbyPost.Enabled = lobbyRenderer?.HasPost == true;
            try{lobbySceneRenderer=new LobbySceneRenderer(previewEnvironment?.Scene);}
            catch(Exception e)when(e is not OutOfMemoryException){Logger.Warning("Lobby geometry: "+e.Message);}
            lobbyFloorHeight=vertexData?.Length>0?MathF.Min(0,vertexData.Min(p=>p.Y)):0;
            if(HasLobbyCamera)ApplyLobbyCamera();
        }
        private bool BeginLobbyFrame()
        {
            drawingLobbyFrame = false;
            originalRenderer.ShadowTexture = 0;
            originalRenderer.Lighting = lobbyLighting.SelectedItem as PreviewLighting;
            originalRenderer.CameraAtViewOrigin=HasWorldCamera;
            lobbySceneRenderer?.SetReflection(originalRenderer.Lighting?.Cubemap);
            originalRenderer.EnvironmentCubemap=lobbySceneRenderer?.Cubemap??0;
            if (lobbyRenderer == null || materialMode.SelectedIndex != 0 || shadeMode != 0 || wireFrameMode == 1) return false;
            drawingLobbyFrame = true;
            if (lobbyShadows.Checked && (originalRenderer.Lighting?.Shadows ?? true))
            {
                lobbyRenderer.BeginShadow(vertexData,originalRenderer.GetLightDirection(modelMatrixData,viewMatrixData),originalRenderer.Lighting?.ShadowBias??.01f);
                GL.BindVertexArray(vao);
                foreach (var draw in materialDraws)
                {
                    var texture = draw.Material.Main?.Texture;
                    var albedo = texture != null && materialTextures.TryGetValue((texture,true),out var handle) ? handle : 0;
                    lobbyRenderer.DrawShadow(draw.Material,albedo,draw.Start,draw.Count);
                }
                GL.BindTexture(TextureTarget.Texture2D,0);
                originalRenderer.ShadowTexture = lobbyRenderer.ShadowTexture;
                originalRenderer.ShadowMatrix = lobbyRenderer.ShadowMatrix;
            }
            var color = glControl.BackColor;
            float Linear(byte v) { var s=v/255f; return s<=.04045f?s/12.92f:MathF.Pow((s+.055f)/1.055f,2.4f); }
            lobbyRenderer.BeginScene(glControl.ClientSize.Width,glControl.ClientSize.Height,new(Linear(color.R),Linear(color.G),Linear(color.B),0));
            var background=lobbyBackground.Checked && previewEnvironment?.Scene?.Model!=null;
            if(background)lobbySceneRenderer?.DrawBackground(HasWorldCamera?Matrix4.Identity:modelMatrixData,viewMatrixData,projMatrixData,originalRenderer.Lighting,animationSeconds,HasWorldCamera);
            var floorHeight = background && HasWorldCamera ? .01f - (float)lobbyActorY.Value : lobbyFloorHeight - .002f;
            if(lobbyFloor.Checked)lobbySceneRenderer?.DrawFloor(modelMatrixData,viewMatrixData,projMatrixData,floorHeight,originalRenderer.ShadowTexture,originalRenderer.ShadowMatrix,background);
            GL.BindVertexArray(vao);
            return true;
        }
        private void ApplyLobbyCamera()
        {
            if(lobbyCamera.SelectedItem is not PreviewLobbyCamera camera)return;
            ResetPreviewCamera();
            var q=new System.Numerics.Quaternion(camera.Rotation.X,camera.Rotation.Y,camera.Rotation.Z,camera.Rotation.W);
            var forward=System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitZ,q);var up=System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitY,q);
            var position=new V3(-camera.Position.X,camera.Position.Y,camera.Position.Z);
            viewMatrixData=Matrix4.LookAt(position,position+new V3(-forward.X,forward.Y,forward.Z),new V3(-up.X,up.Y,up.Z));
            ApplyLobbyActorPlacement();
            UpdateLobbyProjection(glControl.ClientSize);
        }
        private void ApplyLobbyActorPlacement()
        {
            var r=previewEnvironment?.Scene?.CharacterRotation??new Quaternion(0,0,0,1);
            modelMatrixData=Matrix4.CreateFromQuaternion(new OpenTK.Mathematics.Quaternion(r.X,-r.Y,-r.Z,r.W))*Matrix4.CreateTranslation(-(float)lobbyActorX.Value,(float)lobbyActorY.Value,(float)lobbyActorZ.Value);
        }
        private bool UpdateLobbyProjection(System.Drawing.Size size)
        {
            if(!HasLobbyCamera)return false;var camera=(PreviewLobbyCamera)lobbyCamera.SelectedItem;
            projMatrixData=Matrix4.CreatePerspectiveFieldOfView(MathHelper.DegreesToRadians(Math.Clamp(camera.FieldOfView,5,150)),Math.Max(1,size.Width)/(float)Math.Max(1,size.Height),Math.Max(.01f,camera.Near),Math.Max(camera.Near+.1f,camera.Far));
            projMatrixData.M31+=camera.LensShift.X*2;projMatrixData.M32+=camera.LensShift.Y*2;return true;
        }
        private string LobbyDiagnostics()
        {
            var light=lobbyLighting.SelectedItem as PreviewLighting;
            return $"Lighting source: {light?.Source ?? "preview defaults"}\r\nPost profile: {previewEnvironment?.ProfilePath ?? "unavailable"}\r\n"
                + $"Original post: {string.Join(",",previewEnvironment?.Uber?.Keywords??Array.Empty<string>())}; SHA256: {previewEnvironment?.Uber?.Hash ?? "none"}\r\n"
                + $"Exposure: {previewEnvironment?.Exposure}; contrast: {previewEnvironment?.Contrast}; LUT: {previewEnvironment?.Lut?.Name ?? "none"}\r\n"
                + $"Post status: {previewEnvironment?.Error ?? (lobbyRenderer?.HasPost==true?"ready":"unavailable")}\r\n"
                + "Animated self-shadow: 2048px depth map supplied to the original camera-forward shadow receiver. HDR scene: RGBA16F, max 2048px per side.\r\n"
                + $"Reflection: {light?.Cubemap?.Name??"neutral fallback"}; {light?.ReflectionError}\r\nScene: {previewEnvironment?.Scene?.Source}; {previewEnvironment?.Scene?.Error}\r\n"
                + $"Background original draws: {lobbySceneRenderer?.OriginalDraws}/{lobbySceneRenderer?.DrawCount}; camera: {(lobbyCamera.SelectedItem as PreviewLobbyCamera)?.Source}\r\n"
                + $"Actor placement: {previewEnvironment?.Scene?.CharacterPositionSource}\r\n"
                + "Original lobby meshes, static Cinemachine lens/transform presets, baked lightmaps and reflection mip chains are read from the game. Runtime scene timelines and effects are not simulated. Unsupported background passes use baked-lightmap materials.";
        }
    }
}
