using Freppuccino.Shaders;
var src = File.ReadAllText(args.Length > 0 ? args[0] : "../../../../../src/Freppuccino/Shaders/FrepShaderGen.cs");
int a = src.IndexOf("const string ExtrudeLib = \"\"\"") + "const string ExtrudeLib = \"\"\"".Length;
int b = src.IndexOf("\"\"\";", a);
var lib = src[a..b];
var glsl = "#version 450\n#extension GL_EXT_control_flow_attributes : require\nlayout(set = 0, binding = 1) uniform sampler2D sceneData;\nlayout(location = 0) in vec4 vg; layout(location = 1) in vec4 vn; layout(location = 2) in vec4 vl; layout(location = 3) in vec3 vq;\nlayout(location = 0) out vec4 o;\n" + lib + "\nvoid main() { o = vec4(sdExtrude(vq, 1.0, vg, vn, vl)); }\n";
NativeLibs.Install();
byte[] spv;
try { spv = ShaderCompiler.ToSpirv(glsl, ShaderStage.Fragment); }
catch (ShaderCompileException ex) { Console.Error.WriteLine(ex.Message); return 1; }
Console.WriteLine($"SPIR-V {spv.Length} bytes");
var hlsl = ShaderCompiler.ToHlsl(spv);
Console.WriteLine($"HLSL {hlsl.Length} chars, precise statements {hlsl.Split("precise ").Length - 1}");
var msl = ShaderCompiler.ToMsl(spv, ShaderStage.Fragment);
Console.WriteLine($"MSL {msl.Length} chars, spvFAdd/spvFSub/spvFMul calls {msl.Split("spvFAdd(").Length + msl.Split("spvFSub(").Length + msl.Split("spvFMul(").Length - 3}");
var gl = ShaderCompiler.ToGlsl(spv);
Console.WriteLine($"GLSL410 {gl.Length} chars, precise statements {gl.Split("precise ").Length - 1}");
if (args.Length > 1) { File.WriteAllText(Path.Combine(args[1], "extrude.hlsl"), hlsl); File.WriteAllText(Path.Combine(args[1], "extrude.msl"), msl); File.WriteAllText(Path.Combine(args[1], "extrude.glsl"), gl); }
return 0;
