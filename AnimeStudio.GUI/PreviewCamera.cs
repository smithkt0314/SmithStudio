using System;
using OpenTK.Mathematics;
using CameraVector3 = OpenTK.Mathematics.Vector3;

namespace AnimeStudio.GUI
{
    // Camera transforms only; model vertices, animation keys and export units stay unchanged.
    internal sealed class PreviewCamera
    {
        public CameraVector3 Position { get; private set; }
        public CameraVector3 Pivot { get; private set; }
        private float yaw, pitch;
        public float Speed { get; private set; } = 2;
        public float FieldOfView { get; private set; } = MathHelper.PiOver4;
        public float Near { get; private set; } = .01f;
        public float Far { get; private set; } = 10000;
        public CameraVector3 Forward => new(MathF.Sin(yaw)*MathF.Cos(pitch),MathF.Sin(pitch),-MathF.Cos(yaw)*MathF.Cos(pitch));
        public CameraVector3 Right => CameraVector3.Normalize(CameraVector3.Cross(Forward,CameraVector3.UnitY));
        public CameraVector3 Up => CameraVector3.Normalize(CameraVector3.Cross(Right,Forward));
        public Matrix4 View => Matrix4.LookAt(Position,Position+Forward,CameraVector3.UnitY);
        public Matrix4 Projection(int width,int height) => Matrix4.CreatePerspectiveFieldOfView(FieldOfView,Math.Max(1,width)/(float)Math.Max(1,height),Near,Far);

        public void Adopt(Matrix4 view, Matrix4 projection, CameraVector3 pivot)
        {
            var inverse=view.Inverted();Position=inverse.Row3.Xyz;Pivot=pivot;
            var forward=CameraVector3.Normalize(CameraVector3.TransformNormal(-CameraVector3.UnitZ,inverse));
            yaw=MathF.Atan2(forward.X,-forward.Z);pitch=MathF.Asin(Math.Clamp(forward.Y,-.9999f,.9999f));
            FieldOfView=MathF.Abs(projection.M22)>.0001f?2*MathF.Atan(1/MathF.Abs(projection.M22)):MathHelper.PiOver4;
            Near=Math.Clamp(projection.M43/(projection.M33-1),.001f,10);
            Far=10000;
        }

        public void Look(float dx,float dy)
        {
            yaw+=dx*.004f;pitch=Math.Clamp(pitch-dy*.004f,-1.5533f,1.5533f);
        }

        public void Move(CameraVector3 input,float seconds,bool fast)
        {
            var direction=Right*input.X+CameraVector3.UnitY*input.Y+Forward*input.Z;
            if(direction.LengthSquared>0)Position+=CameraVector3.Normalize(direction)*Speed*Math.Clamp(seconds,0,.1f)*(fast?4:1);
        }

        public void Pan(float dx,float dy) { var delta=(-Right*dx+Up*dy)*Speed*.003f;Position+=delta;Pivot+=delta; }
        public void Dolly(float steps) => Position+=Forward*steps*Speed*.25f;
        public void AdjustSpeed(float steps) => Speed=Math.Clamp(Speed*MathF.Pow(1.25f,steps),.01f,1000);
        public void Orbit(float dx,float dy)
        {
            var distance=Math.Max(.001f,(Position-Pivot).Length);Look(dx,dy);Position=Pivot-Forward*distance;
        }
        public void Focus(CameraVector3 min,CameraVector3 max,float aspect)
        {
            Pivot=(min+max)*.5f;
            var radius=Math.Max(.01f,(max-min).Length*.5f);
            var half=Math.Min(FieldOfView*.5f,MathF.Atan(MathF.Tan(FieldOfView*.5f)*Math.Max(.05f,aspect)));
            Position=Pivot-Forward*(radius/MathF.Sin(half)*1.1f);
            Near=Math.Clamp(radius*.001f,.001f,.1f);Far=Math.Max(1000,radius*100);
            Speed=Math.Clamp(radius*1.5f,.05f,100);
        }
    }
}
