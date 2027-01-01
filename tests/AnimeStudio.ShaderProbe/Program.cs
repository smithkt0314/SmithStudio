using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using OpenTK.Windowing.GraphicsLibraryFramework;
using System.Text;
using System.Text.RegularExpressions;

if(args.Length>0 && args[0]=="camera"){PreviewCameraChecks.Run();return;}

using var window = new NativeWindow(new NativeWindowSettings {
    StartVisible = false, StartFocused = false, ClientSize = new Vector2i(64, 64),
    API = ContextAPI.OpenGL, APIVersion = new Version(4, 3), Profile = ContextProfile.Core,
    Title = "PGR original shader compile probe" });
window.Context.MakeCurrent();
GL.LoadBindings(new GLFWBindingsContext());
OpenTK.Graphics.OpenGL.GL.LoadBindings(new GLFWBindingsContext());
Console.WriteLine($"GL {GL.GetString(StringName.Version)} renderer={GL.GetString(StringName.Renderer)}");
if (args.Length > 0 && args[0] == "render") { OriginalRenderChecks.Run(); return; }
if (args.Length > 0 && args[0] == "spine") { SpineRenderChecks.Run(); return; }
if (args.Length > 0 && args[0] == "spine-input") { SpineRenderChecks.RunInputs(); return; }
if (args.Length > 0 && args[0] == "spine-composite") { SpineRenderChecks.RunComposite(); return; }
var root = Path.GetFullPath(args.Length > 0 ? args[0] : "artifacts/pgr-original-shaders");
using var report = new StreamWriter(Path.Combine(root, "opengl-compile.tsv"));
report.WriteLine("Shader\tProgram\tMode\tResult\tActiveUniforms");
int passed = 0, failed = 0, desktopPassed = 0, desktopFailed = 0;
foreach (var folder in Directory.GetDirectories(root, "*.GLES3Plus"))
foreach (var path in Directory.GetFiles(folder, "*.glsl"))
{
    var source = File.ReadAllText(path);
    if (!source.Contains("#ifdef VERTEX") || !source.Contains("#ifdef FRAGMENT")) continue;
    foreach (var mode in new[] { "original-es300", "desktop430-header" })
    {
        int vertex = 0, fragment = 0, program = 0;
        try
        {
            string Stage(string stage) => (mode == "original-es300" ? "#version 300 es\n" : "#version 430 core\n") + "#define " + stage + "\n" + Regex.Replace(source, @"(?m)^\s*#version[^\r\n]*", "");
            int Compile(ShaderType type, string code)
            {
                var handle = GL.CreateShader(type);
                GL.ShaderSource(handle, code); GL.CompileShader(handle);
                GL.GetShader(handle, ShaderParameter.CompileStatus, out var success);
                if (success == 0) { var error = GL.GetShaderInfoLog(handle); GL.DeleteShader(handle); throw new InvalidOperationException(type + ": " + error); }
                return handle;
            }
            vertex = Compile(ShaderType.VertexShader, Stage("VERTEX"));
            fragment = Compile(ShaderType.FragmentShader, Stage("FRAGMENT"));
            program = GL.CreateProgram(); GL.AttachShader(program, vertex); GL.AttachShader(program, fragment); GL.LinkProgram(program);
            GL.GetProgram(program, GetProgramParameterName.LinkStatus, out var linked);
            if (linked == 0) throw new InvalidOperationException("Link: " + GL.GetProgramInfoLog(program));
            GL.GetProgram(program, GetProgramParameterName.ActiveUniforms, out var uniformCount);
            var uniforms = new StringBuilder();
            for (int i = 0; i < uniformCount; i++)
            {
                var name = GL.GetActiveUniform(program, i, out var size, out var type);
                uniforms.AppendLine($"{name}\t{type}\t{size}\tlocation={GL.GetUniformLocation(program, name)}");
            }
            File.WriteAllText(path + "." + mode + ".uniforms.tsv", uniforms.ToString());
            report.WriteLine($"{Path.GetFileName(folder)}\t{Path.GetFileName(path)}\t{mode}\tPASS compile and link original shader arithmetic\t{uniformCount}");
            passed++;
            if (mode == "desktop430-header") desktopPassed++;
        }
        catch (Exception e)
        {
            report.WriteLine($"{Path.GetFileName(folder)}\t{Path.GetFileName(path)}\t{mode}\tFAIL {e.Message.Replace('\r',' ').Replace('\n',' ')}\t0");
            failed++;
            if (mode == "desktop430-header") desktopFailed++;
        }
        finally
        {
            if (program != 0) GL.DeleteProgram(program);
            if (vertex != 0) GL.DeleteShader(vertex);
            if (fragment != 0) GL.DeleteShader(fragment);
        }
        report.Flush();
    }
    Console.WriteLine($"PROBED {Path.GetFileName(folder)}/{Path.GetFileName(path)} pass={passed} fail={failed}");
}
Console.WriteLine($"RESULT pass={passed} fail={failed} desktopPass={desktopPassed} desktopFail={desktopFailed}");
Environment.ExitCode = desktopPassed == 0 || desktopFailed != 0 ? 1 : 0;
