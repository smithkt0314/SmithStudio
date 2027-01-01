using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using OpenTK.Mathematics;
using CameraVector3 = OpenTK.Mathematics.Vector3;

namespace AnimeStudio.GUI
{
    partial class MainForm
    {
        private readonly PreviewCamera previewCamera = new();
        private readonly System.Windows.Forms.Timer cameraTimer = new(){Interval=16};
        private readonly Stopwatch cameraClock = new();
        private bool previewCameraActive, changingPreviewCamera, cameraFast;
        private MouseButtons cameraButtons;
        private int cameraKeys;
        private Point cameraMouse;
        private bool HasWorldCamera => HasLobbyCamera || previewCameraActive;
        private const string CameraHelp = "RMB + mouse: Look | RMB + WASD: Move | Q/E: Down/Up | Shift: Fast\nAlt + LMB: Orbit | MMB: Pan | Wheel: Dolly / RMB + wheel: Speed | F: Focus\nCtrl W: Wireframe | Ctrl S: Shade | Ctrl N: ReNormal";

        private void InitializePreviewCamera()
        {
            KeyUp+=(_,e)=>
            {
                if(e.KeyCode is Keys.ShiftKey or Keys.LShiftKey or Keys.RShiftKey)cameraFast=false;
                cameraKeys&=~CameraKey(e.KeyCode);
                if(cameraKeys==0){cameraTimer.Stop();cameraClock.Reset();}
            };
            Deactivate+=(_,_)=>StopCameraInput();
            glControl.LostFocus+=(_,_)=>StopCameraInput();
            glControl.MouseCaptureChanged+=(_,_)=>{if(!glControl.Capture)StopCameraInput();};
            cameraTimer.Tick+=(_,_)=>
            {
                if(!glControl.Focused || !glControl.Visible || !rmdown || !tabControl2.Enabled){StopCameraInput();return;}
                var dt=(float)cameraClock.Elapsed.TotalSeconds;cameraClock.Restart();
                previewCamera.Move(new(((cameraKeys&8)!=0?1:0)-((cameraKeys&4)!=0?1:0),((cameraKeys&32)!=0?1:0)-((cameraKeys&16)!=0?1:0),((cameraKeys&1)!=0?1:0)-((cameraKeys&2)!=0?1:0)),dt,cameraFast);
                UpdatePreviewCameraView();
            };
            FormClosed+=(_,_)=>cameraTimer.Dispose();
        }

        private static int CameraKey(Keys key)=>key switch{Keys.W=>1,Keys.S=>2,Keys.A=>4,Keys.D=>8,Keys.Q=>16,Keys.E=>32,_=>0};
        private void StopCameraInput()
        {
            cameraKeys=0;cameraFast=false;rmdown=lmdown=false;cameraButtons=MouseButtons.None;cameraTimer.Stop();cameraClock.Reset();
            if(glControl.Capture)glControl.Capture=false;
        }
        private void ResetPreviewCamera() { StopCameraInput();previewCameraActive=false; }

        private (CameraVector3 Min,CameraVector3 Max) PreviewBounds()
        {
            var min=new CameraVector3(float.PositiveInfinity);var max=new CameraVector3(float.NegativeInfinity);
            foreach(var vertex in vertexData)
            {
                var world=CameraVector3.TransformPosition(vertex,modelMatrixData);min=CameraVector3.ComponentMin(min,world);max=CameraVector3.ComponentMax(max,world);
            }
            return (min,max);
        }

        private void BeginPreviewCamera()
        {
            if(previewCameraActive)return;
            var bounds=PreviewBounds();var perspective=Math.Abs(projMatrixData.M44)<.001f;
            if(perspective)previewCamera.Adopt(viewMatrixData,projMatrixData,(bounds.Min+bounds.Max)*.5f);
            else
            {
                previewCamera.Adopt(viewMatrixData,Matrix4.CreatePerspectiveFieldOfView(MathHelper.PiOver4,1,.01f,10000),(bounds.Min+bounds.Max)*.5f);
                previewCamera.Focus(bounds.Min,bounds.Max,glControl.Width/(float)Math.Max(1,glControl.Height));
            }
            changingPreviewCamera=true;
            try{lobbyOriginalCamera.Checked=false;}
            finally{changingPreviewCamera=false;}
            previewCameraActive=true;UpdatePreviewCameraView();StatusStripUpdate(CameraHelp);
        }
        private void UpdatePreviewCameraView()
        {
            viewMatrixData=previewCamera.View;
            projMatrixData=previewCamera.Projection(glControl.ClientSize.Width,glControl.ClientSize.Height);
            glControl.Invalidate();
        }

        private bool HandlePreviewCameraKey(KeyEventArgs e)
        {
            if(!glControl.Visible || !glControl.Focused || vertexData?.Length is not >0 || !tabControl2.Enabled)return false;
            if(e.KeyCode==Keys.F && !e.Control && !e.Alt)
            {
                BeginPreviewCamera();var bounds=PreviewBounds();previewCamera.Focus(bounds.Min,bounds.Max,glControl.Width/(float)Math.Max(1,glControl.Height));UpdatePreviewCameraView();
            }
            else if(rmdown && !e.Control && !e.Alt && (CameraKey(e.KeyCode)!=0 || e.KeyCode is Keys.ShiftKey or Keys.LShiftKey or Keys.RShiftKey))
            {
                BeginPreviewCamera();cameraKeys|=CameraKey(e.KeyCode);cameraFast=e.Shift;
                if(cameraKeys!=0 && !cameraTimer.Enabled){cameraClock.Restart();cameraTimer.Start();}
            }
            else return false;
            e.Handled=e.SuppressKeyPress=true;return true;
        }

        private bool CameraMouseDown(MouseEventArgs e)
        {
            if(vertexData?.Length is not >0)return false;
            glControl.Focus();cameraMouse=e.Location;cameraButtons|=e.Button;rmdown=(cameraButtons&MouseButtons.Right)!=0;
            BeginPreviewCamera();glControl.Capture=true;return true;
        }
        private bool CameraMouseMove(MouseEventArgs e)
        {
            if(cameraButtons==MouseButtons.None)return previewCameraActive;
            var dx=e.X-cameraMouse.X;var dy=e.Y-cameraMouse.Y;cameraMouse=e.Location;
            if((cameraButtons&MouseButtons.Right)!=0)previewCamera.Look(dx,dy);
            else if((cameraButtons&MouseButtons.Middle)!=0)previewCamera.Pan(dx,dy);
            else if((cameraButtons&MouseButtons.Left)!=0)previewCamera.Orbit(dx,dy);
            UpdatePreviewCameraView();return true;
        }
        private void CameraMouseUp(MouseEventArgs e)
        {
            cameraButtons&=~e.Button;rmdown=(cameraButtons&MouseButtons.Right)!=0;
            if(!rmdown){cameraKeys=0;cameraTimer.Stop();cameraClock.Reset();}
            if(cameraButtons==MouseButtons.None)glControl.Capture=false;
        }
        private bool CameraMouseWheel(MouseEventArgs e)
        {
            if(vertexData?.Length is not >0)return false;
            BeginPreviewCamera();
            if(rmdown){previewCamera.AdjustSpeed(e.Delta/120f);StatusStripUpdate($"Camera speed: {previewCamera.Speed:F2} units/s\n"+CameraHelp);}
            else previewCamera.Dolly(e.Delta/120f);
            UpdatePreviewCameraView();return true;
        }
    }
}
