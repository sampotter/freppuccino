using System.Runtime.InteropServices;
using Freppuccino.Shaders;
NativeLibs.Install();
foreach (var arg in args)
{
    var parts = arg.Split('|');
    var src = File.ReadAllText(parts[1]);
    if (parts[1].EndsWith(".frag"))
    {
        var fh = ShaderCompiler.ToHlsl(ShaderCompiler.ToSpirv(src, ShaderStage.Fragment));
        File.WriteAllText(parts[0] + ".hlsl", fh);
        var fd = Dx.Disassemble(Dx.Compile(fh));
        File.WriteAllText(parts[0] + ".asm", fd);
        var fl = fd.Split('\n');
        Console.WriteLine($"{parts[0],-12} {fl.FirstOrDefault(l => l.Contains("dcl_temps"))?.Trim(),-14} {fl.FirstOrDefault(l => l.Contains("instruction slots used"))?.Trim()}");
        continue;
    }
    int a = src.IndexOf("const string ExtrudeLib = \"\"\"") + "const string ExtrudeLib = \"\"\"".Length;
    int b = src.IndexOf("\"\"\";", a);
    var lib = src[a..b];
    for (int i = 2; i + 1 < parts.Length; i += 2) { var n = lib.Replace(parts[i], parts[i + 1]); if (n == lib) throw new Exception("no change " + parts[i]); lib = n; }
    var glsl = "#version 450\n#extension GL_EXT_control_flow_attributes : require\nlayout(set = 0, binding = 1) uniform sampler2D sceneData;\nlayout(location = 0) in vec4 vg; layout(location = 1) in vec4 vn; layout(location = 2) in vec4 vl; layout(location = 3) in vec3 vq;\nlayout(location = 0) out vec4 o;\n" + lib + "\nvoid main() { o = vec4(sdExtrude(vq, 1.0, vg, vn, vl)); }\n";
    var hlsl = ShaderCompiler.ToHlsl(ShaderCompiler.ToSpirv(glsl, ShaderStage.Fragment));
    File.WriteAllText(parts[0] + ".glsl", glsl);
    File.WriteAllText(parts[0] + ".hlsl", hlsl);
    var code = Dx.Compile(hlsl);
    var dis = Dx.Disassemble(code);
    File.WriteAllText(parts[0] + ".asm", dis);
    var lines = dis.Split('\n');
    var temps = lines.FirstOrDefault(l => l.Contains("dcl_temps"))?.Trim();
    var instr = lines.FirstOrDefault(l => l.Contains("instruction slots used"))?.Trim();
    Console.WriteLine($"{parts[0],-12} {temps,-14} {instr}");
}
static unsafe class Dx
{
    [DllImport("d3dcompiler_47.dll")] static extern int D3DCompile(byte[] src, nuint size, string? name, IntPtr defs, IntPtr inc, string entry, string target, uint f1, uint f2, out IntPtr code, out IntPtr errs);
    [DllImport("d3dcompiler_47.dll")] static extern int D3DDisassemble(IntPtr data, nuint size, uint flags, string? comments, out IntPtr dis);
    static byte[] Blob(IntPtr b) { var vt = *(IntPtr**)b; var ptr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)vt[3])(b); var len = ((delegate* unmanaged[Stdcall]<IntPtr, nuint>)vt[4])(b); var r = new byte[(int)len]; Marshal.Copy(ptr, r, 0, r.Length); return r; }
    public static byte[] Compile(string hlsl) { var s = System.Text.Encoding.UTF8.GetBytes(hlsl); int hr = D3DCompile(s, (nuint)s.Length, "x.hlsl", IntPtr.Zero, IntPtr.Zero, "main", "ps_5_0", 1u << 15, 0, out var code, out var errs); if (hr < 0) throw new Exception(System.Text.Encoding.UTF8.GetString(Blob(errs))); return Blob(code); }
    public static string Disassemble(byte[] code) { fixed (byte* p = code) { D3DDisassemble((IntPtr)p, (nuint)code.Length, 0, null, out var d); return System.Text.Encoding.UTF8.GetString(Blob(d)).TrimEnd('\0'); } }
}
