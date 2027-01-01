using AnimeStudio.GUI;
using OpenTK.Mathematics;

internal static class PreviewCameraChecks
{
    public static void Run()
    {
        void Check(bool pass,string message){if(!pass)throw new Exception(message);}
        bool Close(Vector3 a,Vector3 b)=>(a-b).Length<1e-4f;
        var camera=new PreviewCamera();
        var position=new Vector3(3.55f,1.095f,4.856f);var target=new Vector3(3,1,0);
        var view=Matrix4.LookAt(position,target,Vector3.UnitY);var projection=Matrix4.CreatePerspectiveFieldOfView(.761f,.8f,.3f,100);
        camera.Adopt(view,projection,target);
        Check(Close(camera.Position,position),"Original camera position jumped on first input");
        Check(Close(camera.Forward,(target-position).Normalized()),"Original camera forward changed on adoption");
        Check(Math.Abs(camera.FieldOfView-.761f)<1e-4,"Original FOV was discarded");
        camera.Move(Vector3.UnitZ,.05f,false);var moved=camera.Position-position;
        Check(Close(moved,camera.Forward*camera.Speed*.05f),"W did not move forward at the configured speed");
        var before=camera.Position;camera.Move(new Vector3(1,0,1),.05f,true);
        Check(Math.Abs((camera.Position-before).Length-camera.Speed*.05f*4)<1e-4,"Diagonal movement or Shift boost is wrong");
        var pivot=camera.Pivot;var distance=(camera.Position-pivot).Length;camera.Orbit(100,40);
        Check(Math.Abs((camera.Position-pivot).Length-distance)<1e-4,"Orbit changed distance to pivot");
        camera.Look(100000,100000);Check(float.IsFinite(camera.View.M11),"Look produced an invalid matrix at extreme pitch");
        camera.Focus(new(-.5f,0,-.5f),new(.5f,2,.5f),.8f);
        var vp=camera.View*camera.Projection(640,800);
        foreach(var x in new[]{-.5f,.5f})foreach(var y in new[]{0f,2f})foreach(var z in new[]{-.5f,.5f})
        {
            var p=Vector4.TransformRow(new Vector4(x,y,z,1),vp);
            Check(p.W>0 && Math.Abs(p.X/p.W)<=1 && Math.Abs(p.Y/p.W)<=1,"F focus cropped a model corner");
        }
        var speed=camera.Speed;camera.AdjustSpeed(1);Check(camera.Speed>speed,"RMB wheel did not increase speed");
        camera.AdjustSpeed(-100000);Check(camera.Speed>0,"Camera speed reached zero");
        Console.WriteLine("PASS CAMERA: original pose/FOV adoption, WASD direction, normalized diagonal, Shift boost, stable orbit/pitch, F framing, speed limits");
    }
}
