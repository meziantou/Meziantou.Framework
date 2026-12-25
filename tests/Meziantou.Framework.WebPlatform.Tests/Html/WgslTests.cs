using Meziantou.Framework.WebPlatform.Infra;
using Meziantou.Framework.WebPlatform.Wgsl;

namespace Meziantou.Framework.WebPlatform.Tests.Html;

/// <summary>The WGSL front end of WebGPU: lexer, parser, checker, const-expressions, layout and uniformity analysis.</summary>
public sealed class WgslTests
{
    private static WgslModule Compile(string source, WgslCompileOptions? options = null) => WgslCompiler.Compile(source, options ?? WgslCompileOptions.AllExtensions);

    private static WgslModule CompileOk(string source, WgslCompileOptions? options = null)
    {
        var module = Compile(source, options);
        Assert.True(module.Success, string.Join('\n', module.Messages.Select(message => $"{message.Line}:{message.LinePosition}: {message.Text}")));
        return module;
    }

    private static WgslMessage CompileError(string source, WgslCompileOptions? options = null)
    {
        var module = Compile(source, options);
        Assert.False(module.Success, "the compilation should fail");
        return module.Messages.First(message => message.Severity == WgslSeverity.Error);
    }

    private static WgslConst EvaluateConst(string expression, string? declarations = null)
    {
        var module = CompileOk($"{declarations}\nconst result = {expression};");
        var declaration = (WgslValueDeclaration)module.Unit!.Declarations.First(declaration => declaration.Name == "result");
        return declaration.Constant!;
    }

    [Theory]
    [InlineData("")]
    [InlineData("// comment only")]
    [InlineData("/* nested /* block */ comment */")]
    [InlineData("const a = 1; const b = a + 2;")]
    [InlineData("const a: array<i32, 2> = array(1, 2);")]
    [InlineData("var<private> a: vec2<f32>;")]
    [InlineData("var<private> a: array<vec2<f32>, 4>;")]
    [InlineData("alias T = vec4<f32>; var<private> a: T;")]
    [InlineData("struct S { a: f32, b: vec3<f32>, } var<private> s: S;")]
    [InlineData("fn f(a: i32) -> i32 { return a * 2; } fn g() { _ = f(1); }")]
    [InlineData("fn f() { var a = 1; a += 2; a++; a--; let b = a << 1u; _ = b; }")]
    [InlineData("fn f() { var a: i32; if a < 2 { a = 1; } else if a > 3 { a = 2; } else { a = 3; } }")]
    [InlineData("fn f() { var i = 0; loop { if i > 3 { break; } continuing { i++; } } }")]
    [InlineData("fn f() { var i = 0; loop { continuing { i++; break if i > 3; } } }")]
    [InlineData("fn f() { for (var i = 0; i < 4; i++) { if i == 2 { continue; } } }")]
    [InlineData("fn f() { var i = 0; while i < 4 { i++; } }")]
    [InlineData("fn f(x: i32) { switch x { case 1, 2: { } case 3 { } default { } } }")]
    [InlineData("fn f(x: u32) { switch x { case 1u, default: { } } }")]
    [InlineData("fn f() { var a = vec4(1.0, 2.0, 3.0, 4.0); let b = a.xyz; let c = a.rg; a.x = b.y + c.x; }")]
    [InlineData("fn f() { var m = mat2x2<f32>(1, 2, 3, 4); let v = m * vec2(1.0, 2.0); let w = m[1]; _ = v + w; }")]
    [InlineData("fn f() { var a: array<i32, 4>; let p = &a; (*p)[1] = 2; p[2] = 3; }")]
    [InlineData("fn g(p: ptr<function, i32>) { *p = 1; } fn f() { var a: i32; g(&a); }")]
    [InlineData("fn f() { let a = select(1, 2, true); let b = select(vec2(1.0), vec2(2.0), vec2(true, false)); _ = a; _ = b; }")]
    [InlineData("fn f() { let a = bitcast<u32>(1.0f); let b = bitcast<vec2<f32>>(vec2(1u, 2u)); _ = a; _ = b; }")]
    [InlineData("fn f() { let a = array<f32, 2>(); let b = vec3<i32>(); _ = a[0] + f32(b.x); }")]
    [InlineData("fn f() { let x = 1; let y = x < 2 && x > 0; _ = y || false; }")]
    [InlineData("fn f() { _ = vec2<f32>(vec2<i32>(1, 2)); _ = f32(1u); _ = u32(-1.5); }")]
    [InlineData("enable f16; fn f() { let a: f16 = 1.5h; let b = vec2<f16>(a); _ = b; }")]
    [InlineData("fn f(x: i32) -> i32 { return x / 2 + (x << 31u); }")]
    [InlineData("@group(0) @binding(0) var<storage, read_write> a: atomic<i32>; fn f() { atomicLoad(&a); }")]
    [InlineData("const zero = 0i; fn f() { let a = false && (1 / zero) == 0; let b = true || sqrt(-1.0) == 0.0; }")]
    [InlineData("fn f() { let a = true || array(1i, 2i)[(1i / 0i) + 2i] == 1i; let b = false && vec2(1i, 2i)[(1i / 0i) - 1i] == 1i; let c = true || (1u << ((1u / 0u) + 40u)) == 0u; }")]
    [InlineData("@group(0) @binding(0) var<storage> a: i32; @group(0) @binding(0) var<storage> b: i32; @compute @workgroup_size(1) fn main() { _ = a; } @compute @workgroup_size(1) fn other() { _ = b; }")]
    [InlineData("struct S { @align(8) a: i32, @builtin(position) @invariant p: vec4f }")]
    [InlineData("@group(0) @binding(0) var t: texture_1d<f32>; @group(0) @binding(1) var s: sampler; fn f() { _ = textureSampleLevel(t, s, 0.0, 0); }")]
    [InlineData("diagnostic(off, derivative_uniformity); fn f() { }")]
    [InlineData("requires readonly_and_readwrite_storage_textures; fn f() { }")]
    [InlineData("const_assert 1 + 1 == 2; fn f() { const_assert true; }")]
    [InlineData("fn f() { let a = array(1, 2, 3); let b = a[2]; _ = b; }")]
    [InlineData("fn f() { var<function> x: i32 = 1; _ = x; }")]
    [InlineData("fn f() { let a = frexp(1.5); let b = modf(2.5f); _ = a.fract + f32(a.exp) + b.whole; }")]
    [InlineData("fn f() -> vec4f { return vec4f(1); }")]
    [InlineData("fn f() { let a = 0x1p4; let b = 0x1.8p1f; let c = 1e3; let d = .5; let e = 5.; _ = a + b + c + d + e; }")]
    [InlineData("fn f() { let a = array<array<i32, 2>, 2>(array(1, 2), array(3, 4)); _ = a[1][0]; }")]
    [InlineData("fn f() { var x: i32; { var x: f32; x = 1.0; } x = 2; }")]
    [InlineData("fn f() { let a = 1 + 2u; let b = 1 + 2.0f; _ = a; _ = b; }")]
    [InlineData("var<workgroup> w: array<atomic<u32>, 4>; @compute @workgroup_size(1) fn main() { atomicAdd(&w[0], 1u); _ = atomicLoad(&w[1]); }")]
    [InlineData("override size = 4u; var<workgroup> w: array<u32, size>; @compute @workgroup_size(size) fn main() { _ = w[0]; }")]
    [InlineData("@id(3) override a: f32 = 1.0; override b = a * 2; fn f() { _ = b; }")]
    [InlineData("fn f() { var a: array<u32, 2048>; }")]
    [InlineData("var<private> a: array<array<mat3x3<f32>, 67>, 3>; @compute @workgroup_size(1) fn main() { _ = a; }")]
    [InlineData("override cond: bool; override thirty_one = 31u; override foo = cond && i32(1 << thirty_one) < 0;")]
    [InlineData("@group(0) @binding(0) var<storage, read_write> out: array<u32>; @compute @workgroup_size(1) fn main() { out[0] = u32(2 << out[1]); }")]
    [InlineData("var<private> unused: array<u32, 100000>; var<private> a: array<u32, 2048>; @compute @workgroup_size(1) fn main() { a[0] = 1u; }")]
    [InlineData("requires immediate_address_space; struct S { a: u32, b: mat2x2f } var<immediate> data: S; @compute @workgroup_size(1) fn main() { let p: ptr<immediate, S> = &data; _ = (*p).b; }")]
    [InlineData("var<immediate> a: u32; var<immediate> b: u32; @compute @workgroup_size(1) fn main_a() { _ = a; } @compute @workgroup_size(1) fn main_b() { _ = b; }")]
    [InlineData("enable dual_source_blending; struct S { @location(0) @blend_src(0) a: vec4f, @location(0) @blend_src(1) b: vec4f }")]
    [InlineData("const a = -((-9223372036854775807 - 1)); const_assert a == (-9223372036854775807 - 1); const_assert 0 << 64u == 0; const b = 10; const_assert b--3 == 13;")]
    [InlineData("requires unrestricted_pointer_parameters; override x: u32; var<workgroup> v: array<u32, x>; fn bar(p: ptr<workgroup, array<u32, x>>) { } fn foo() { bar(&v); }")]
    [InlineData("struct S { @size(2147483647) a: f32 }")]
    [InlineData("fn f() { var a: array<u32, 2048>; for (var i = 0u; i < 2048u; i++) { a[i] = i; } }")]
    [InlineData("const a = array<f32, 65536>(); const_assert a[65535] == 0.0; struct S { a: array<vec4f, 16383>, b: vec4f } const s = S();")]
    [InlineData("fn f() { loop { let cond = false; continue; continuing { break if cond; } } }")]
    [InlineData("fn f() { loop { continue; let cond = false; continuing { break if false; } } }")]
    [InlineData("enable subgroup_size_control; @compute @workgroup_size(8) @subgroup_size(4) fn main(@builtin(subgroup_size) size: u32) { _ = subgroupAdd(size); }")]
    [InlineData("enable subgroups; @fragment fn main(@builtin(subgroup_invocation_id) id: u32) -> @location(0) vec4u { return vec4u(quadBroadcast(id, 3), subgroupBallot(true).x, 0, 0); }")]
    public void Compile_Valid(string source)
    {
        CompileOk(source);
    }

    [Theory]
    [InlineData("fn f() { let a = 1 }", "expected")]
    [InlineData("fn f() { let a = b; }", "unresolved identifier 'b'")]
    [InlineData("const a = 1; const a = 2;", "redeclaration of 'a'")]
    [InlineData("fn f() { let a: i32 = 1.5; }", "")]
    [InlineData("fn f() { var a: u32 = -1; }", "")]
    [InlineData("const a = 1 / 0;", "")]
    [InlineData("const a: array<i32, 2> = array(1, 2, 3);", "")]
    [InlineData("fn f() { let a = array(1, 2); _ = a[2]; }", "")]
    [InlineData("fn f() -> i32 { }", "must end with a return statement")]
    [InlineData("fn f() { break; }", "")]
    [InlineData("fn f() { continue; }", "")]
    [InlineData("fn f() { loop { continuing { return; } } }", "")]
    [InlineData("fn f() { f(); }", "recursion")]
    [InlineData("fn f() { g(); } fn g() { f(); }", "recursion")]
    [InlineData("fn f(x: i32) { switch x { case 1 { } } }", "default")]
    [InlineData("fn f(x: i32) { switch x { case 1, 1 { } default { } } }", "")]
    [InlineData("const_assert 1 == 2;", "const assertion failed")]
    [InlineData("fn f() { let a = 1; a = 2; }", "")]
    [InlineData("var<private> a: atomic<u32>;", "atomic")]
    [InlineData("fn f() { let a: f16 = 1.0h; }", "f16")]
    [InlineData("enable unknown_extension;", "unknown extension")]
    [InlineData("requires unknown_feature;", "")]
    [InlineData("@must_use fn f() -> i32 { return 1; } fn g() { f(); }", "")]
    [InlineData("fn f() { _ = sqrt(true); }", "no matching overload")]
    [InlineData("fn f() { _ = bitcast<u32>(vec2(1u, 2u)); }", "bitcast")]
    [InlineData("const a = 1i << 32u;", "")]
    [InlineData("fn f() { let a = vec3(1.0); let b = a.xw; }", "")]
    [InlineData("fn f() { let a = vec3(1.0); let b = a.xr; }", "")]
    [InlineData("fn f() { let x = 1; let y = x < 2 < 3; }", "")]
    [InlineData("var a: i32;", "")]
    [InlineData("@group(0) @binding(0) var<storage> s: atomic<u32>;", "read_write")]
    [InlineData("@vertex fn main() -> vec4f { return vec4f(); }", "exactly one")]
    [InlineData("@vertex fn main() -> @location(0) vec4f { return vec4f(); }", "position")]
    [InlineData("@compute fn main() { }", "workgroup_size")]
    [InlineData("@compute @workgroup_size(0) fn main() { }", "at least 1")]
    [InlineData("@compute @workgroup_size(1) fn main() -> @location(0) f32 { return 1.0; }", "cannot return")]
    [InlineData("@fragment fn main(@location(0) a: i32) { }", "flat")]
    [InlineData("@fragment fn main(@builtin(position) a: vec3f) { }", "must be of type")]
    [InlineData("@fragment fn main(@builtin(vertex_index) a: u32) { }", "cannot be used")]
    [InlineData("@fragment fn main(@location(0) a: f32, @location(0) b: f32) { }", "more than once")]
    [InlineData("@fragment fn main(a: f32) { }", "exactly one")]
    [InlineData("@vertex fn main() -> @builtin(position) vec4f { workgroupBarrier(); return vec4f(); }", "workgroupBarrier")]
    [InlineData("var<workgroup> w: u32; @fragment fn main() { w = 1u; }", "workgroup")]
    [InlineData("@compute @workgroup_size(1) fn main() { _ = dpdx(1.0); }", "dpdx")]
    [InlineData("@compute @workgroup_size(1) fn main() { main(); }", "")]
    [InlineData("struct S { a: array<f32>, b: f32 }", "last member")]
    [InlineData("fn f() { var a: array<f32>; }", "")]
    [InlineData("fn f() { let s = 1.5f; let t = s % true; }", "")]
    [InlineData("fn f() { var a: array<u32, 4096>; var b: u32; }", "function address space")]
    [InlineData("var<private> a: array<u32, 4096>; var<private> b: u32; @compute @workgroup_size(1) fn main() { a[0] = b; }", "private variables")]
    [InlineData("var<private> a: array<vec4u, 1000000000>; @compute @workgroup_size(1) fn main() { a[0].x = 1u; }", "too large")]
    [InlineData("fn f() { _ = array<f32, 268435455>(); }", "more than the 65536 of a const-expression")]
    [InlineData("fn f() { let x = array<f32, 2147483647>(); }", "more than the 65536 of a const-expression")]
    [InlineData("const_assert array<f32, 2000000000>()[0] == 0.0;", "more than the 65536 of a const-expression")]
    [InlineData("const a = array<array<f32, 46000>, 46000>();", "more than the 65536 of a const-expression")]
    [InlineData("struct S { a: f32, b: array<f32, 65536> } fn f() { _ = S(); }", "more than the 65536 of a const-expression")]
    [InlineData("struct S { a: array<u32, 2147483647>, b: u32 } const s = S();", "more than the 65536 of a const-expression")]
    [InlineData("struct S { a: array<u32, 2147483647>, b: array<u32, 2147483647> } const s = S();", "too large")]
    [InlineData("fn f() { let a = false && array<u32, 100000>()[0] == 0u; }", "more than the 65536 of a const-expression")]
    [InlineData("enable f16; const v = length(vec2(-65504.0h, -63.96875h));", "cannot be represented")]
    [InlineData("const v = faceForward(vec2f(1), vec2f(-3e38), vec2f(-3e38));", "cannot be represented")]
    [InlineData("const v = refract(vec2f(1), vec2f(0), 1e30f);", "cannot be represented")]
    [InlineData("const v = mix(vec2f(-3e38), vec2f(-3e38), -3e38f);", "cannot be represented")]
    [InlineData("const v = dot(vec3(0x7fffffffffffffff, 1, -1), vec3(1, 1, 1));", "cannot be represented")]
    [InlineData("fn f(x: i32) -> i32 { return x / 0; }", "division by zero")]
    [InlineData("fn f(x: vec2u) -> vec2u { return x % vec2(1u, 0u); }", "division by zero")]
    [InlineData("fn f() { var v = 1; v /= 0; }", "division by zero")]
    [InlineData("fn f(x: u32) -> u32 { return x << 32u; }", "shift amount")]
    [InlineData("fn f(x: f32) -> f32 { return clamp(x, 2.0, 1.0); }", "low bound")]
    [InlineData("fn f(x: f32) -> f32 { return smoothstep(1.0, 1.0, x); }", "edges")]
    [InlineData("fn f(e: u32) -> u32 { return extractBits(e, 2u, 31u); }", "at most 32")]
    [InlineData("fn f(e: u32, b: u32) -> u32 { return insertBits(e, b, 31u, 2u); }", "at most 32")]
    [InlineData("fn f(x: f32) -> f32 { return ldexp(x, 129); }", "too large")]
    [InlineData("fn f(x: u32) -> u32 { let a = array(1, 2, 3); return u32(a[3]); }", "out of bounds")]
    [InlineData("fn f() { let a = true || array(1i, 2i)[2] == 1i; }", "out of bounds")]
    [InlineData("@group(0) @binding(0) var<storage> a: i32; @group(0) @binding(0) var<storage> b: i32; @compute @workgroup_size(1) fn main() { _ = a; _ = b; }", "same group and binding")]
    [InlineData("struct S { @align(2) a: i32 }", "multiple of the alignment")]
    [InlineData("@group(0) @binding(0) @binding(0) var<storage> a: i32;", "duplicate attribute")]
    [InlineData("@compute() @workgroup_size(1) fn main() { }", "does not take arguments")]
    [InlineData("struct S { @builtin(position) @invariant() p: vec4f }", "does not take arguments")]
    [InlineData("@vertex fn main() -> @builtin(position, frag_depth) vec4f { return vec4f(); }", "argument")]
    [InlineData("struct S { @invariant a: vec4f }", "@invariant")]
    [InlineData("struct S { @builtin(workgroup_id_linear) a: u32 }", "unknown built-in")]
    [InlineData("var<immediate> data: array<u32, 4>;", "immediate address space")]
    [InlineData("struct S { a: vec2<bool> } var<immediate> data: S;", "immediate address space")]
    [InlineData("alias P = ptr<immediate, atomic<u32>>;", "immediate address space")]
    [InlineData("var<immediate, read> data: u32;", "access mode")]
    [InlineData("@group(0) @binding(0) var<immediate> data: u32;", "@group and @binding")]
    [InlineData("var<immediate> data: u32; fn f() { *(&data) = 1u; }", "")]
    [InlineData("fn f() { var<immediate> data: u32; }", "function address space")]
    [InlineData("var<immediate> a: u32; var<immediate> b: u32; fn read_b() -> u32 { return b; } @compute @workgroup_size(1) fn main() { _ = a + read_b(); }", "immediate variables 'a' and 'b'")]
    [InlineData("@diagnostic(off, derivative_uniformity) @diagnostic(warning, derivative_uniformity) fn f() { }", "duplicate diagnostic attributes")]
    [InlineData("fn f() { loop { } }", "the loop never ends")]
    [InlineData("@vertex fn main() -> @builtin(position) vec4f { discard; return vec4f(); }", "'discard' statement cannot be used in a vertex shader")]
    [InlineData("alias p = ptr<private, atomic<u32>>;", "atomic types cannot be used in the private address space")]
    [InlineData("alias p = ptr<function, array<i32>>;", "runtime-sized arrays")]
    [InlineData("override n = 4; @group(0) @binding(0) var<storage> a: array<u32, n>;", "storage address space")]
    [InlineData("fn f() { return; for (;;) { continue; } }", "the loop never ends")]
    [InlineData("@group(0) @binding(0) var t: texture_2d<f32>; @group(0) @binding(1) var s: sampler; @fragment fn main() { let d = dpdx(1); if d > 0 { _ = textureSample(t, s, vec2f()); } }", "uniform control flow")]
    [InlineData("fn f() { loop { continue; let cond = false; continuing { break if cond; } } }", "skips its declaration")]
    [InlineData("fn f() { var i = 0; loop { if i >= 4 { break; } if i % 2 == 0 { continue; } let step = 2; continuing { i = i + step; } } }", "skips its declaration")]
    [InlineData("var<function> foo: i32;", "function address space")]
    [InlineData("// a \0 character", "null character")]
    [InlineData("override size = 1; fn f(a: ptr<private, array<u32, size>>) { }", "sized by an override")]
    [InlineData("override x: u32; alias T = array<array<u32, x>, 4>;", "cannot be an array element")]
    [InlineData("fn f() { var a: array<u32, 4096>; var b: array<u32, 2>; }", "function address space")]
    [InlineData("enable dual_source_blending; struct S { @location(0) @blend_src(0) a: vec4f, @location(0) @blend_src(1) b: vec4f, @location(1) c: vec4f }", "")]
    [InlineData("enable dual_source_blending; struct S { @location(0) @blend_src(0) a: vec4f, @location(0) @blend_src(1) b: vec4i }", "")]
    [InlineData("fn f() { var v = vec4f(); v.xzx = vec3f(); }", "more than once")]
    [InlineData("@fragment fn main() -> @builtin(frag_depth, nearest) f32 { return 0; }", "'less' or 'greater'")]
    [InlineData("@group(0) @binding(0) var<storage, read_write> v: buffer; fn f() { _ = bufferView<vec4u>(&v, 4); }", "multiple of 16")]
    [InlineData("@group(0) @binding(0) var<uniform> v: buffer<8>; fn f() { _ = bufferView<vec4u>(&v, 0); }", "too small")]
    [InlineData("requires unrestricted_pointer_parameters; @group(0) @binding(0) var<uniform> v: buffer<8>; fn h(p: ptr<uniform, buffer>, q: ptr<uniform, buffer>) { _ = bufferView<u32>(p, 0); g(q); } fn g(p: ptr<uniform, buffer>) { _ = bufferView<vec4u>(p, 0); } fn f() { h(&v, &v); }", "too small")]
    [InlineData("@group(0) @binding(0) var<storage> v: buffer<32>; fn f() { _ = bufferView<vec4u>(&v, 32); }", "exceeds the buffer")]
    [InlineData("@group(0) @binding(0) var<storage, read_write> v: buffer; fn f() { _ = bufferView<atomic<u32>>(&v, 0); }", "cannot be the view of a buffer")]
    [InlineData("struct S { a: u32, b: atomic<u32> } @group(0) @binding(0) var<storage, read_write> v: buffer; fn f() { _ = bufferView<S>(&v, 0); }", "cannot be the view of a buffer")]
    [InlineData("@group(0) @binding(0) var<storage, read_write> v: buffer; fn f() { _ = bufferArrayView<array<atomic<u32>>>(&v, 0, 4); }", "cannot be the view of a buffer")]
    [InlineData("@group(0) @binding(0) var<storage, read_write> v: buffer; fn f() { let b = *(&v); }", "")]
    [InlineData("var<private> v: buffer<16>;", "")]
    [InlineData("@group(0) @binding(0) var<storage, read_write> a: atomic<vec2u>;", "atomic_vec2u_min_max")]
    [InlineData("enable atomic_vec2u_min_max; var<workgroup> a: atomic<vec2u>; fn f() { atomicStoreMin(&a, vec2u()); }", "no matching overload")]
    [InlineData("enable atomic_vec2u_min_max; @group(0) @binding(0) var<storage, read_write> a: atomic<vec2u>; fn f() { _ = atomicLoad(&a); }", "no matching overload")]
    [InlineData("enable atomic_vec2u_min_max; @group(0) @binding(0) var<storage, read_write> a: atomic<vec2u>; fn f() { atomicStoreMax(&a, vec2i()); }", "no matching overload")]
    [InlineData("@compute @workgroup_size(64) fn main() { _ = subgroupElect(); }", "subgroups")]
    [InlineData("enable subgroups; @compute @workgroup_size(64) fn main() { _ = subgroupBroadcast(1u, 128u); }", "")]
    [InlineData("enable subgroups; @compute @workgroup_size(64) fn main() { _ = subgroupShuffleDown(1u, 200u); }", "[0, 128)")]
    [InlineData("enable subgroups; @vertex fn main() -> @builtin(position) vec4f { _ = subgroupElect(); return vec4f(); }", "subgroupElect")]
    [InlineData("enable subgroups; @compute @workgroup_size(4) @subgroup_size(4) fn main() { }", "subgroup_size_control")]
    [InlineData("enable subgroup_size_control; @compute @workgroup_size(6) @subgroup_size(6) fn main() { }", "power of two")]
    [InlineData("enable subgroup_size_control; @compute @workgroup_size(4) @subgroup_size(4.0) fn main() { }", "integer")]
    [InlineData("enable subgroup_size_control; @fragment @subgroup_size(4) fn main() -> @location(0) vec4f { return vec4f(); }", "@subgroup_size")]
    [InlineData("fn f() { false(1); }", "reserved word")]
    [InlineData("fn f() { true(1) = 1; }", "reserved word")]
    [InlineData("fn f() { for (false(); false; ) { } }", "reserved word")]
    [InlineData("fn f() { for (; false; true()) { } }", "reserved word")]
    public void Compile_Invalid(string source, string expectedMessage)
    {
        var error = CompileError(source);
        Assert.Contains(expectedMessage, error.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Compile_ExpressionDepth()
    {
        // The chains of binary operators are not nested, but the passes recurse through them: the depth of a tree is limited
        var tooDeep = CompileError("@group(0) @binding(0) var<storage, read_write> out: array<f32>;\n@compute @workgroup_size(1) fn main() { out[0] = out[1]" + string.Concat(Enumerable.Repeat(" + 1", 100_000)) + "; }");
        Assert.Equal("the expression is too deep", tooDeep.Text);

        var tooDeepIndexes = CompileError("fn f() { var a: array<f32, 1>; _ = a" + string.Concat(Enumerable.Repeat("[0]", 2000)) + "; }");
        Assert.Equal("the expression is too deep", tooDeepIndexes.Text);

        // The parentheses and the pointer operators of the left-hand side of an assignment count in the depth of its postfix chains
        var swizzles = string.Concat(Enumerable.Repeat(".xy", 400));
        var parenthesizedTarget = "v";
        var pointerTarget = "v";
        for (var i = 0; i < 3; i++)
        {
            parenthesizedTarget = "(" + parenthesizedTarget + ")" + swizzles;
            pointerTarget = "*&(" + pointerTarget + ")" + swizzles;
        }

        Assert.Equal("the expression is too deep", CompileError("fn f() { var v: vec2f; " + parenthesizedTarget + " = vec2f(); }").Text);
        Assert.Equal("the expression is too deep", CompileError("fn f() { var v: vec2f; " + pointerTarget + " += vec2f(); }").Text);
        Assert.Equal("the expression is too deep", CompileError("fn f() { var v: vec2f; " + parenthesizedTarget + ".x++; }").Text);

        // The deepest expressions are compiled and run on a stack of 1 MB (the stack of the threads of the thread pool on Windows)
        var source = "@group(0) @binding(0) var<storage, read_write> out: array<f32>;\n@compute @workgroup_size(1) fn main() { out[0] = out[1]" + string.Concat(Enumerable.Repeat(" + 1", WgslParser.MaxExpressionDepth - 3)) + "; }";
        byte[]? data = null;
        var thread = new Thread(() => data = Execute(source, 8), maxStackSize: 1024 * 1024);
        thread.Start();
        thread.Join();
        Assert.Equal((float)(WgslParser.MaxExpressionDepth - 3), BitConverter.ToSingle(data!, 0));
    }

    public static TheoryData<string, float> GetDeepShaders()
    {
        const string Output = "@group(0) @binding(0) var<storage, read_write> out: array<f32>;\n";
        const string Main = "@compute @workgroup_size(1) fn main() ";
        const int ChainLength = 3000;
        return new()
        {
            // The deepest chain of operators
            { Output + Main + "{ out[0] = out[1]" + Repeat(" + 1", WgslParser.MaxExpressionDepth - 3) + "; }", WgslParser.MaxExpressionDepth - 3 },

            // The deepest chain of swizzles of a value and of a memory view
            { Output + Main + "{ let v = vec2f(out[1] + 1); out[0] = v" + Repeat(".xy", WgslParser.MaxExpressionDepth - 3) + ".x; }", 1 },
            { Output + Main + "{ var v = vec2f(out[1] + 1); out[0] = v" + Repeat(".xy", WgslParser.MaxExpressionDepth - 3) + ".x; }", 1 },

            // Nested parentheses, unary operators and calls, in nested statements
            { Output + Main + Repeat("{ if out[1] == 0 ", 60) + "{ out[0] = " + Repeat("(", 120) + "out[1] + 1" + Repeat(")", 120) + "; }" + Repeat(" }", 60), 1 },
            { Output + Main + "{ " + Repeat("loop { ", 60) + "out[0] = " + Repeat("- ", 120) + "(out[1] + 1); " + Repeat("break; }", 60) + " }", 1 },
            { Output + Main + "{ out[0] = " + Repeat("abs(", 60) + "out[1] + 1" + Repeat(")", 60) + "; }", 1 },

            // The declarations that depend on the next one are not nested, and their number is not limited
            { string.Concat(Enumerable.Range(0, ChainLength).Select(i => $"const c{i} = c{i + 1} + 1;\n")) + $"const c{ChainLength} = 0;\n" + Output + Main + "{ out[0] = out[1] + c0; }", ChainLength },
            { string.Concat(Enumerable.Range(0, ChainLength).Select(i => $"alias T{i} = T{i + 1};\n")) + $"alias T{ChainLength} = f32;\n" + Output + Main + "{ out[0] = out[1] + T0(1); }", 1 },
            { string.Concat(Enumerable.Range(0, ChainLength).Select(i => $"fn call{i}(v: f32) -> f32 {{ return call{i + 1}(v) + 1; }}\n")) + $"fn call{ChainLength}(v: f32) -> f32 {{ return v; }}\n" + Output + Main + "{ out[0] = call0(out[1]); }", ChainLength },
        };

        static string Repeat(string value, int count) => string.Concat(Enumerable.Repeat(value, count));
    }

    [Theory]
    [MemberData(nameof(GetDeepShaders))]
    public void Execute_DeepShaderOnANearlyExhaustedStack(string source, float expected)
    {
        // A script can create a shader module at the bottom of a deep recursion
        byte[]? data = null;
        RunOnANearlyExhaustedStack(() => data = Execute(source, 8));
        Assert.Equal(expected, BitConverter.ToSingle(data!, 0));
    }

    [Fact]
    public void ValidateFunctions_DeepOverrideExpressionOnANearlyExhaustedStack()
    {
        var operands = string.Concat(Enumerable.Repeat(" + 1", WgslParser.MaxExpressionDepth - 3));
        var module = CompileOk($"override a = 1i; override b = a{operands}; var<private> p: i32; @compute @workgroup_size(1) fn main() {{ p = a{operands}; p = p{operands}; p = p / (b{operands}); }}");
        var entryPoint = module.FindEntryPoint(name: null, WgslShaderStage.Compute)!;
        (WgslOverrideValues? Values, string? Error) result = default;
        string? error = "not validated";
        RunOnANearlyExhaustedStack(() =>
        {
            result = WgslOverrideValues.Resolve(module.Unit!, [], used: null);
            error = result.Values!.ValidateFunctions(entryPoint);
        });
        Assert.Null(result.Error);
        Assert.Null(error);
        var declaration = module.Unit!.Declarations.OfType<WgslValueDeclaration>().Single(declaration => declaration.Name == "b");
        Assert.Equal(WgslParser.MaxExpressionDepth - 2, ((WgslScalarConst)result.Values!.Get(declaration)!).Int);
    }

    [Fact]
    public void Compile_NearlyExhaustedStackWithoutThreads()
    {
        var text = "";
        RunOnANearlyExhaustedStack(() => text = CompileError("fn f() { _ = 1; }").Text, simulatesBrowser: true);
        Assert.Equal("the shader is too complex", text);
    }

    [Fact]
    public void Compile_LongDependencyChainsWithoutThreads()
    {
        // The declarations are resolved and the call graph is sorted without nesting a call per declaration of a chain, so
        // that the stack of the thread does not limit the length of the chains
        const int ChainLength = 10_000;
        var chains = "@group(0) @binding(b0) var<storage, read_write> out: array<T0>;\n"
            + string.Concat(Enumerable.Range(0, ChainLength).Select(static i => $"const c{i} = c{i + 1} + 1;\nalias T{i} = T{i + 1};\noverride o{i} = o{i + 1} + 1;\nconst b{i} = b{i + 1};\nfn call{i}(v: T{i}) -> f32 {{ return call{i + 1}(v) + 1; }}\n"))
            + $"const c{ChainLength} = 0;\nalias T{ChainLength} = f32;\noverride o{ChainLength} = 1i;\nconst b{ChainLength} = 0;\nfn call{ChainLength}(v: f32) -> f32 {{ return v; }}\n"
            + "@compute @workgroup_size(1) fn main() { out[0] = call0(out[1]) + f32(c0) + f32(o0); }";
        var cycle = string.Concat(Enumerable.Range(0, ChainLength).Select(static i => $"const c{i} = c{(i + 1) % ChainLength} + 1;\n"));
        var recursion = string.Concat(Enumerable.Range(0, ChainLength).Select(static i => $"fn call{i}() {{ call{(i + 1) % ChainLength}(); }}\n"));

        WgslModule? module = null;
        string[] errors = [];
        RunWithoutThreads(() =>
        {
            module = Compile(chains);
            errors =
            [
                CompileError(cycle).Text,
                CompileError(recursion).Text,
                CompileError("alias A = array<B, 1>; struct B { a: C } alias C = A;").Text,
                CompileError("const a = 1; const b = b;").Text,
                CompileError("fn f() { g(); } fn g() { h(); } fn h() { g(); }").Text,
            ];
        });

        Assert.True(module!.Success, string.Join('\n', module.Messages.Select(message => message.Text)));
        var declaration = module.Unit!.Declarations.OfType<WgslValueDeclaration>().Single(declaration => declaration.Name == "c0");
        Assert.Equal(ChainLength, ((WgslScalarConst)declaration.Constant!).Int);
        Assert.Equal(["cyclic dependency found: 'c0'", "recursion is not allowed: 'call0'", "cyclic dependency found: 'A'", "cyclic dependency found: 'b'", "recursion is not allowed: 'g'"], errors);
    }

    /// <summary>Runs an action on a thread of 1 MB that cannot continue a deep recursion on another thread, as in a browser application.</summary>
    private static void RunWithoutThreads(Action action)
    {
        Exception? exception = null;
        var thread = new Thread(() =>
        {
            StackGuard.SimulatesBrowser = true;
            exception = Record.Exception(action);
        }, maxStackSize: 1024 * 1024);
        thread.Start();
        thread.Join();
        Assert.Null(exception);
    }

    internal static void RunOnANearlyExhaustedStack(Action action, bool simulatesBrowser = false)
    {
        Exception? exception = null;
        var thread = new Thread(() =>
        {
            StackGuard.SimulatesBrowser = simulatesBrowser;
            Recurse(() => exception = Record.Exception(action));
        }, maxStackSize: 1024 * 1024);
        thread.Start();
        thread.Join();
        Assert.Null(exception);

        static void Recurse(Action action)
        {
            if (StackGuard.HasSufficientStack)
            {
                Recurse(action);

                // The recursive call must not be optimized to a tail call, which does not use the stack
                GC.KeepAlive(action);
            }
            else
            {
                action();
            }
        }
    }

    [Fact]
    public void Compile_TypeNesting()
    {
        // The nested types are declared with aliases and structures, so that the nesting of the expressions does not limit them
        var arrays = Compile(GetNestedTypes(count: 254, static i => $"alias T{i} = array<T{i - 1}, 1>;", "v"));
        Assert.True(arrays.Success);
        Assert.Equal(WgslChecker.MaxTypeNesting, arrays.Unit!.Declarations.OfType<WgslVariableDeclaration>().Single().StoreType!.NestingDepth);

        Assert.True(Compile(GetNestedTypes(count: 254, static i => $"struct T{i} {{ a: T{i - 1} }}", "v")).Success);
        Assert.Equal("the nesting of the type is too deep", CompileError(GetNestedTypes(count: 255, static i => $"alias T{i} = array<T{i - 1}, 1>;", "v")).Text);
        Assert.Equal("the nesting of the type is too deep", CompileError(GetNestedTypes(count: 20_000, static i => $"alias T{i} = array<T{i - 1}, 1>;", "v")).Text);
        Assert.Equal("the nesting of the type is too deep", CompileError(GetNestedTypes(count: 20_000, static i => $"struct T{i} {{ a: T{i - 1} }}", "v")).Text);

        // The type of a constructor without template arguments is inferred
        var constants = "const c0 = array(1f);\n" + string.Concat(Enumerable.Range(1, 20_000).Select(static i => $"const c{i} = array(c{i - 1});\n"));
        Assert.Equal("the nesting of the type is too deep", CompileError(constants).Text);

        static string GetNestedTypes(int count, Func<int, string> declare, string variable)
            => "alias T0 = array<f32, 1>;\n" + string.Join('\n', Enumerable.Range(1, count).Select(declare)) + $"\nvar<private> {variable}: T{count};\n@compute @workgroup_size(1) fn main() {{ {variable} = {variable}; }}";
    }

    [Fact]
    public void Compile_ErrorPosition()
    {
        var error = CompileError("fn f() {\n  let a = b;\n}");
        Assert.Equal(2, error.Line);
        Assert.Equal(11, error.LinePosition);
    }

    [Fact]
    public void Compile_TemplateDisambiguation()
    {
        // a < b is a comparison, array<i32, 2> is a template list; (a<b, c>d) is two comparisons
        CompileOk("fn f() { let a = 1; let b = 2; let c = 3; let d = 4; let x = (a < b) && (c > d); let y = array<i32, 2>(a, b); _ = x; _ = y; }");
        CompileOk("fn f() { let a = 1; let b = 2; _ = (a<b) == (a>b); }");
    }

    [Fact]
    public void Compile_UnknownDiagnosticRuleIsAWarning()
    {
        var module = CompileOk("diagnostic(warning, unknown_rule); fn f() { }");
        Assert.Contains(module.Messages, message => message.Severity == WgslSeverity.Warning);

        var attribute = CompileOk("@diagnostic(warning, unknown_rule) fn f() { @diagnostic(off, other_rule) { } }");
        Assert.Equal(2, attribute.Messages.Count(message => message.Severity == WgslSeverity.Warning));
    }

    [Fact]
    public void Compile_BraceNesting()
    {
        // 127 levels of braces, the function body included, and the expressions they contain
        CompileOk("fn f() { var a = 0; " + string.Concat(Enumerable.Repeat("{ ", 126)) + "a = (1 + (2 * a));" + string.Concat(Enumerable.Repeat(" }", 126)) + " }");

        var error = CompileError("fn f() { " + string.Concat(Enumerable.Repeat("{ ", 127)) + string.Concat(Enumerable.Repeat(" }", 127)) + " }");
        Assert.Equal("the nesting of the statements is too deep", error.Text);
    }

    [Theory]
    [InlineData("1 + 2", "3")]
    [InlineData("7 / 2", "3")]
    [InlineData("-7 % 3", "-1")]
    [InlineData("7.0 / 2", "3.5")]
    [InlineData("1u << 31u", "2147483648")]
    [InlineData("-8 >> 1u", "-4")]
    [InlineData("abs(-3)", "3")]
    [InlineData("max(1, 2)", "2")]
    [InlineData("clamp(5, 0, 3)", "3")]
    [InlineData("countOneBits(7u)", "3")]
    [InlineData("countLeadingZeros(1u)", "31")]
    [InlineData("countTrailingZeros(0u)", "32")]
    [InlineData("firstLeadingBit(-1i)", "-1")]
    [InlineData("firstLeadingBit(0x10u)", "4")]
    [InlineData("firstTrailingBit(0x10u)", "4")]
    [InlineData("reverseBits(1u)", "2147483648")]
    [InlineData("extractBits(0xF0u, 4u, 4u)", "15")]
    [InlineData("extractBits(-16i, 4u, 4u)", "-1")]
    [InlineData("insertBits(0u, 3u, 4u, 2u)", "48")]
    [InlineData("dot(vec2(1, 2), vec2(3, 4))", "11")]
    [InlineData("dot(vec2i(2147483647, 20), vec2i(1, 1))", "-2147483629")]
    [InlineData("dot(vec2u(4294967295u, 2u), vec2u(1u, 1u))", "1")]
    [InlineData("u32(-1.5)", "0")]
    [InlineData("i32(3.9)", "3")]
    [InlineData("u32(1e20)", "4294967295")]
    [InlineData("pack4x8unorm(vec4(1.0, 0.0, 0.5, 1.0))", "4286578943")]
    [InlineData("pack2x16float(vec2(1.0, 2.0))", "1073757184")]
    [InlineData("dot4U8Packed(0x01020304u, 0x01010101u)", "10")]
    [InlineData("dot4I8Packed(0xFFFFFFFFu, 0x01010101u)", "-4")]
    [InlineData("bitcast<u32>(1.0f)", "1065353216")]
    [InlineData("bitcast<u32>(4294967295)", "4294967295")]
    [InlineData("bitcast<vec2<u32>>(vec2(0, 2147483648))", "vec2<u32>(0, 2147483648)")]
    [InlineData("bitcast<u32>(-1i)", "4294967295")]
    [InlineData("bitcast<i32>(-1)", "-1")]
    [InlineData("all(vec2(true, false))", "false")]
    [InlineData("any(vec2(true, false))", "true")]
    [InlineData("select(1, 2, true)", "2")]
    [InlineData("determinant(mat2x2(1.0, 2.0, 3.0, 4.0))", "-2")]
    [InlineData("1.0 == 1.0", "true")]
    [InlineData("2147483647i + 1i", "-2147483648")]
    [InlineData("0u - 1u", "4294967295")]
    [InlineData("-(-2147483647i - 1i)", "-2147483648")]
    [InlineData("1 >> 64u", "0")]
    [InlineData("-1 >> 64u", "-1")]
    [InlineData("vec2() == vec2(0, 0)", "vec2<bool>(true, true)")]
    [InlineData("length(-3.0)", "3")]
    [InlineData("distance(-1.0, 2.0)", "3")]
    [InlineData("pow(2.0, 3.0)", "8")]
    [InlineData("pow(0.0, 2.0)", "0")]
    [InlineData("ldexp(1, 3i)", "8")]
    public void ConstExpression(string expression, string expected)
    {
        var value = EvaluateConst(expression);
        Assert.Equal(expected, value.ToString());
    }

    [Theory]
    [InlineData("sqrt(-1.0)")]
    [InlineData("1.0 / 0.0")]
    [InlineData("clamp(1, 3, 2)")]
    [InlineData("smoothstep(1.0, 1.0, 0.5)")]
    [InlineData("-2147483648i / -1i")]
    [InlineData("bitcast<f32>(0x7F800000u)")]
    [InlineData("bitcast<u32>(-1)")]
    [InlineData("bitcast<u32>(4294967296)")]
    [InlineData("bitcast<vec2<u32>>(vec2(0, -1))")]
    [InlineData("ldexp(1.0f, 200)")]
    [InlineData("9223372036854775807 + 1")]
    [InlineData("normalize(vec2(-1.7976931348623157e+308, -1.7976931348623157e+308))")]
    [InlineData("cross(vec3(3.4e38f, 3.4e38f, 0.0f), vec3(3.4e38f, -3.4e38f, 0.0f))")]
    [InlineData("pack2x16float(vec2(65504.0f, 65505.0f))")]
    [InlineData("unpack2x16float(0xFFFFu)")]
    [InlineData("pow(-2.0, 2.0)")]
    [InlineData("pow(0.0, 0.0)")]
    public void ConstExpression_Error(string expression)
    {
        CompileError($"const result = {expression};");
    }

    [Fact]
    public void Layout_Struct()
    {
        var module = CompileOk("struct S { a: f32, b: vec3<f32>, c: f32, @align(16) d: f32, @size(8) e: f32, f: mat3x3<f32>, g: array<vec2<f32>, 3> } @group(0) @binding(0) var<storage> s: S;");
        var structure = ((WgslStructDeclaration)module.Unit!.Declarations.First(declaration => declaration.Name == "S")).Type!;
        Assert.Equal([0, 16, 28, 32, 36, 48, 96], structure.Members.Select(member => member.Offset).ToArray());
        Assert.Equal(16, structure.Align);
        Assert.Equal(128, structure.Size);
    }

    [Fact]
    public void Layout_UniformStructMemberSpacing()
    {
        // Without uniform_buffer_standard_layout, a structure member is followed by at least roundUp(16, size) bytes
        var source = "struct A { x: f32 } struct S { a: A, b: f32 } @group(0) @binding(0) var<uniform> u: S;";
        var options = new WgslCompileOptions { LanguageFeatures = new(StringComparer.Ordinal) };
        CompileError(source, options);
        CompileOk(source);
        CompileError("@group(0) @binding(0) var<uniform> u: array<f32, 4>;", options);
        CompileOk("@group(0) @binding(0) var<uniform> u: array<vec4f, 4>;", options);
    }

    [Theory]
    [InlineData("@group(0) @binding(0) var<storage, read_write> b: array<u32>; @compute @workgroup_size(64) fn main(@builtin(local_invocation_index) i: u32) { if b[i] == 0u { workgroupBarrier(); } }")]
    [InlineData("@group(0) @binding(0) var<storage, read_write> b: array<u32>; @compute @workgroup_size(64) fn main(@builtin(local_invocation_index) i: u32) { if i == 0u { return; } workgroupBarrier(); }")]
    [InlineData("var<private> p: u32; @compute @workgroup_size(64) fn main() { if p == 0u { storageBarrier(); } }")]
    [InlineData("@compute @workgroup_size(64) fn main(@builtin(local_invocation_index) i: u32) { var x = 0u; if i == 0u { x = 1u; } if x == 0u { workgroupBarrier(); } }")]
    [InlineData("fn g(x: u32) { if x == 0u { workgroupBarrier(); } } @compute @workgroup_size(64) fn main(@builtin(local_invocation_index) i: u32) { g(i); }")]
    [InlineData("fn g() { workgroupBarrier(); } @compute @workgroup_size(64) fn main(@builtin(local_invocation_index) i: u32) { if i == 0u { g(); } }")]
    [InlineData("@compute @workgroup_size(64) fn main(@builtin(local_invocation_index) i: u32) { for (var j = 0u; j < i; j++) { workgroupBarrier(); } }")]
    [InlineData("@group(0) @binding(0) var t: texture_2d<f32>; @group(0) @binding(1) var s: sampler; @fragment fn main(@location(0) uv: vec2f) -> @location(0) vec4f { if uv.x > 0.5 { return textureSample(t, s, uv); } return vec4f(); }")]
    [InlineData("@fragment fn main(@location(0) uv: vec2f) -> @location(0) vec4f { var c = vec4f(); if uv.x > 0.5 { c = vec4f(dpdx(uv.x)); } return c; }")]
    [InlineData("@fragment fn main(@location(0) uv: vec2f) -> @location(0) vec4f { if uv.x > 0.5 { return vec4f(dpdx(uv.x)); } return vec4f(); }")]
    [InlineData("fn store(p: ptr<function, u32>) { *p = 0u; } @compute @workgroup_size(64) fn main(@builtin(local_invocation_index) i: u32) { var x = array(i, i); store(&x[0]); if x[1] == 0u { workgroupBarrier(); } }")]
    [InlineData("fn keep(p: ptr<function, u32>, c: bool) { if c { *p = 0u; } } @compute @workgroup_size(64) fn main(@builtin(local_invocation_index) i: u32) { var x = i; keep(&x, true); if x == 0u { workgroupBarrier(); } }")]
    [InlineData("@compute @workgroup_size(64) fn main(@builtin(local_invocation_index) i: u32) { var v = vec4u(i); if dot((&v).yw, vec2u()) > 0u { workgroupBarrier(); } }")]
    [InlineData("fn foo(p: ptr<function, u32>) { if *p > 0u { workgroupBarrier(); } } @compute @workgroup_size(64) fn main(@builtin(local_invocation_index) i: u32) { var x = i; foo(&x); }")]
    [InlineData("enable subgroups; @compute @workgroup_size(64) fn main(@builtin(local_invocation_index) i: u32) { if i == 0u { _ = subgroupElect(); } }")]
    [InlineData("enable subgroups; @compute @workgroup_size(64) fn main(@builtin(local_invocation_index) i: u32) { _ = subgroupShuffleUp(1u, i); }")]
    [InlineData("enable subgroups; @compute @workgroup_size(64) fn main() { if subgroupAdd(1u) == 0u { workgroupBarrier(); } }")]
    [InlineData("enable subgroups; @compute @workgroup_size(64) fn main(@builtin(subgroup_id) s: u32) { if s == 0u { workgroupBarrier(); } }")]
    [InlineData("enable subgroups; @fragment fn main(@builtin(subgroup_size) size: u32) -> @location(0) vec4f { if size == 32u { _ = subgroupElect(); } return vec4f(); }")]
    public void Uniformity_Error(string source)
    {
        var error = CompileError(source);
        Assert.Contains("uniform", error.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("@compute @workgroup_size(64) fn main(@builtin(workgroup_id) w: vec3u) { if w.x == 0u { workgroupBarrier(); } }")]
    [InlineData("@group(0) @binding(0) var<uniform> u: u32; @compute @workgroup_size(64) fn main() { if u == 0u { workgroupBarrier(); } }")]
    [InlineData("var<workgroup> w: u32; @compute @workgroup_size(64) fn main() { if workgroupUniformLoad(&w) == 0u { workgroupBarrier(); } }")]
    [InlineData("@compute @workgroup_size(64) fn main(@builtin(local_invocation_index) i: u32) { var x = i; x = 0u; if x == 0u { workgroupBarrier(); } }")]
    [InlineData("@compute @workgroup_size(64) fn main(@builtin(local_invocation_index) i: u32) { for (var j = 0u; j < 4u; j++) { workgroupBarrier(); } }")]
    [InlineData("@compute @workgroup_size(64) fn main(@builtin(local_invocation_index) i: u32) { if i == 0u { } workgroupBarrier(); }")]
    [InlineData("@compute @workgroup_size(64) fn main(@builtin(local_invocation_index) i: u32) { loop { if i == 0u { break; } } workgroupBarrier(); }")]
    [InlineData("@fragment fn main(@location(0) uv: vec2f) -> @location(0) vec4f { if uv.x > 0.5 { discard; } return vec4f(dpdx(uv.x)); }")]
    [InlineData("diagnostic(off, derivative_uniformity); @fragment fn main(@location(0) uv: vec2f) -> @location(0) vec4f { if uv.x > 0.5 { return vec4f(dpdx(uv.x)); } return vec4f(); }")]
    [InlineData("fn store(p: ptr<function, u32>) { *p = 0u; } @compute @workgroup_size(64) fn main(@builtin(local_invocation_index) i: u32) { var x = i; store(&x); if x == 0u { workgroupBarrier(); } }")]
    [InlineData("fn foo(p: ptr<function, u32>) { if *p > 0u { workgroupBarrier(); } } @compute @workgroup_size(64) fn main(@builtin(local_invocation_index) i: u32) { var x = i; x = 1u; foo(&x); }")]
    [InlineData("@compute @workgroup_size(64) fn main(@builtin(local_invocation_index) i: u32) { loop { return; continuing { break if i == 0u; } } workgroupBarrier(); }")]
    [InlineData("enable subgroups; @compute @workgroup_size(64) fn main(@builtin(subgroup_id) s: u32, @builtin(subgroup_size) size: u32) { if s == 0u && size == 32u { _ = subgroupElect(); } }")]
    [InlineData("enable subgroups; @compute @workgroup_size(64) fn main(@builtin(local_invocation_index) i: u32) { if subgroupAdd(1u) == 0u { _ = quadSwapX(i); } }")]
    [InlineData("enable subgroups; diagnostic(off, subgroup_uniformity); @compute @workgroup_size(64) fn main(@builtin(local_invocation_index) i: u32) { if i == 0u { _ = subgroupElect(); } }")]
    public void Uniformity_Valid(string source)
    {
        CompileOk(source);
    }

    [Theory]
    [InlineData("fn f(a: ptr<function, i32>, b: ptr<function, i32>) { *a = 1; _ = *b; } fn g() { var x: i32; f(&x, &x); }")]
    [InlineData("var<private> x: array<i32, 4>; fn f(a: ptr<private, i32>, b: ptr<private, i32>) { *a += 1; *b = 2; } fn g() { f(&x[0], &x[1]); }")]
    [InlineData("struct S { a: i32, b: i32 } var<private> x: S; fn f(a: ptr<private, i32>, b: ptr<private, i32>) { (*a)++; _ = *b; } fn g() { f(&x.a, &x.b); }")]
    [InlineData("var<private> x: i32; fn f(p: ptr<private, i32>) { x = 1; _ = *p; } fn g() { f(&x); }")]
    [InlineData("var<private> x: i32; fn h(p: ptr<private, i32>) { *p = 1; } fn f(a: ptr<private, i32>, b: ptr<private, i32>) { let c = &*a; h(c); _ = *b; } fn g() { f(&x, &x); }")]
    [InlineData("var<private> x: array<i32, 4>; fn h(a: ptr<private, i32>, b: ptr<private, i32>) { *a = *b; } fn f(a: ptr<private, array<i32, 4>>, b: ptr<private, array<i32, 4>>) { h(&(*a)[0], &(*b)[0]); } fn g() { f(&x, &x); }")]
    [InlineData("var<workgroup> x: atomic<i32>; fn f(a: ptr<workgroup, atomic<i32>>, b: ptr<workgroup, atomic<i32>>) { atomicStore(a, 1); _ = atomicLoad(b); } fn g() { f(&x, &x); }")]
    public void AliasAnalysis_Error(string source)
    {
        // The unrestricted_aliasing language feature removes the alias analysis
        var error = CompileError(source, new WgslCompileOptions { LanguageFeatures = [.. WgslCompileOptions.SupportedLanguageFeatures.Where(static feature => feature != "unrestricted_aliasing")] });
        Assert.Contains("aliased pointer argument", error.Text, StringComparison.Ordinal);
        CompileOk(source);
    }

    [Theory]
    [InlineData("fn f(a: ptr<function, i32>, b: ptr<function, i32>) { _ = *a; _ = *b; } fn g() { var x: i32; f(&x, &x); }")]
    [InlineData("fn f(a: ptr<function, i32>, b: ptr<function, i32>) { *a = 1; *b = 2; } fn g() { var x: i32; var y: i32; f(&x, &y); }")]
    [InlineData("fn f(a: ptr<function, i32>, b: ptr<function, i32>) { *a = 1; { let p = &*&(*b); } } fn g() { var x: i32; f(&x, &x); }")]
    [InlineData("var<private> v: i32; fn f(p: ptr<private, i32>) { *p = *p + 1; } fn g() { f(&v); }")]
    [InlineData("fn f() { var v: i32; let a = &v; let b = &v; *a = 1; *b = 2; }")]
    [InlineData("var<private> x: i32; var<private> y: i32; fn f(p: ptr<private, i32>) { x = 1; *p = 2; } fn g() { f(&y); }")]
    [InlineData("var<workgroup> x: i32; fn f(a: ptr<workgroup, i32>, b: ptr<workgroup, i32>) -> i32 { return workgroupUniformLoad(a) + workgroupUniformLoad(b); } fn g() { _ = f(&x, &x); }")]
    public void AliasAnalysis_Valid(string source)
    {
        CompileOk(source);
    }

    [Theory]
    [InlineData("@group(0) @binding(0) var s: sampler; @group(0) @binding(1) var t: texture_1d<f32>; fn f() { _ = textureSample(t, s, 0.0f); } @vertex fn main() -> @builtin(position) vec4f { f(); return vec4f(); }", "textureSample")]
    [InlineData("@group(0) @binding(0) var s: sampler; @group(0) @binding(1) var t: texture_2d<f32>; @compute @workgroup_size(1) fn main() { _ = textureSample(t, s, vec2f()); }", "textureSample")]
    [InlineData("@group(0) @binding(0) var<storage, read_write> a: atomic<u32>; @vertex fn main() -> @builtin(position) vec4f { atomicStore(&a, 1u); return vec4f(); }", "atomicStore")]
    public void Builtin_StageRestriction(string source, string function)
    {
        var error = CompileError(source);
        Assert.Contains($"'{function}' cannot be used", error.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Uniformity_WarningFilter()
    {
        var module = CompileOk("@fragment fn main(@location(0) uv: vec2f) -> @location(0) vec4f { if uv.x > 0.5 { @diagnostic(warning, derivative_uniformity) { return vec4f(dpdx(uv.x)); } } return vec4f(); }");
        Assert.Contains(module.Messages, message => message.Severity == WgslSeverity.Warning);
    }

    [Fact]
    public void Uniformity_TooManyVariablesAndControlFlow()
    {
        CompileOk(Function("f", variables: 500, "loop { break; }", count: 500) + Function("g", variables: 500, "if true { }", count: 500));

        var loops = CompileError(Function("f", variables: 1100, "loop { break; }", count: 1000));
        Assert.Equal("the function 'f' has too many variables, loops and branches for the uniformity analysis", loops.Text);

        var branches = CompileError(Function("g", variables: 2000, "if true { }", count: 3000));
        Assert.Equal("the function 'g' has too many variables, loops and branches for the uniformity analysis", branches.Text);

        static string Function(string name, int variables, string statement, int count)
            => $"fn {name}() {{\n" + string.Concat(Enumerable.Range(0, variables).Select(static i => $"var v{i}: u32;\n")) + string.Concat(Enumerable.Repeat(statement + "\n", count)) + "}\n";
    }

    [Fact(DisableParallelization = true)]
    public void Uniformity_ManyRequirements_FindsTheRequirementNotSatisfiedInLinearTime()
    {
        // 50,000 barriers in uniform control flow, then a barrier in non-uniform control flow: the nodes that reach the
        // non-uniform node are found once, instead of a search from each barrier
        var source = "@compute @workgroup_size(64) fn main(@builtin(local_invocation_index) i: u32) {\n"
            + string.Concat(Enumerable.Repeat("workgroupBarrier();\n", 50_000))
            + "if i == 0u { workgroupBarrier(); }\n}\n";

        var error = CpuTimeBudget.Run("Analyzing the uniformity of many barriers", TimeSpan.FromSeconds(5), () => CompileError(source));

        Assert.Contains("uniform", error.Text, StringComparison.Ordinal);
        Assert.Equal(source.LastIndexOf("workgroupBarrier", StringComparison.Ordinal), error.Offset);
    }

    [Fact]
    public void EntryPoint_Reflection()
    {
        var module = CompileOk("""
            struct VertexOutput {
                @builtin(position) position: vec4f,
                @location(0) @interpolate(flat) id: u32,
                @location(1) color: vec4f,
            }

            @vertex fn vs(@builtin(vertex_index) index: u32, @location(0) position: vec2f) -> VertexOutput {
                return VertexOutput(vec4f(position, 0, 1), index, vec4f(1));
            }

            @fragment fn fs(input: VertexOutput) -> @location(0) vec4f {
                return input.color;
            }
            """);

        var vertex = module.FindEntryPoint(name: null, WgslShaderStage.Vertex)!;
        Assert.Equal(["vertex_index", null], vertex.Inputs.Select(input => input.Builtin).ToArray());
        Assert.Equal([null, 0], vertex.Inputs.Select(input => input.Location).ToArray());
        Assert.Equal(["position", null, null], vertex.Outputs.Select(output => output.Builtin).ToArray());
        Assert.Equal("flat", vertex.Outputs[1].Interpolation!.Type);

        var fragment = module.FindEntryPoint("fs", WgslShaderStage.Fragment)!;
        Assert.Equal(3, fragment.Inputs.Count);
        Assert.Null(module.FindEntryPoint("vs", WgslShaderStage.Fragment));
    }

    [Fact]
    public void Lexer_TemplateLists()
    {
        var (starts, ends) = WgslLexer.DiscoverTemplateLists("var<private> a: array<vec2<f32>, (1 < 2)>; let b = c < d > (e);");
        Assert.Equal(4, starts.Count);
        Assert.Equal(4, ends.Count);
    }

    // Runs the compute entry point of a module with one workgroup, on a storage buffer of 'size' bytes bound to every buffer variable
    private static byte[] Execute(string source, int size, long budget = 1_000_000)
    {
        var module = CompileOk(source);
        var entryPoint = module.FindEntryPoint(name: null, WgslShaderStage.Compute)!;
        var program = WebGpu.ShaderCompiler.Compile(entryPoint, WgslOverrideValues.Empty);
        var data = new byte[size];
        var lanes = 1;
        var roots = new WebGpu.ShaderRoot[WebGpu.ShaderProgram.FirstBindingRoot + program.Bindings.Count];
        roots[WebGpu.ShaderProgram.LaneRoot] = new WebGpu.ShaderRoot(new byte[Math.Max(1, program.LaneMemorySize * lanes)], 0, program.LaneMemorySize, program.LaneMemorySize);
        roots[WebGpu.ShaderProgram.WorkgroupRoot] = new WebGpu.ShaderRoot(new byte[program.WorkgroupMemorySize], 0, program.WorkgroupMemorySize);
        roots[WebGpu.ShaderProgram.ImmediateRoot] = new WebGpu.ShaderRoot([], 0, 0);
        foreach (var binding in program.Bindings)
        {
            roots[binding.Root] = new WebGpu.ShaderRoot(data, 0, size);
        }

        var execution = program.CreateExecution(lanes, roots, new WebGpu.ShaderBudget(budget));
        program.Run(execution, WebGpu.ShaderMask.Create(lanes));
        return data;
    }

    [Theory]
    [InlineData("reflect", "vec3f(1.5, -2.25, 0.1)", "vec3f(0.6, 0.0, -0.8)")]
    [InlineData("reflect", "vec3f(1e30, 2, 3)", "vec3f(1e-3, 1e3, 7)")]
    [InlineData("reflect", "vec3h(1.5, -2.25, 0.1)", "vec3h(0.6, 0.3, -0.8)")]
    [InlineData("reflect", "vec2f(0.1, 0.7)", "vec2f(3.3, 0.2)")]
    [InlineData("reflect", "vec4f(0.1, 0.7, -9.3, 1e-9)", "vec4f(3.3, 0.2, 1, 8)")]
    [InlineData("cross", "vec3f(1.1, -2.2, 0.1)", "vec3f(0.6, 0.7, -0.8)")]
    [InlineData("cross", "vec3f(1e18, 1.7, 0.3)", "vec3f(3.1, 1e19, 0.9)")]
    [InlineData("cross", "vec3h(1.1, -2.2, 0.1)", "vec3h(0.6, 0.7, -0.8)")]
    public void Execute_TheVectorFunctionsAgreeWithTheConstantEvaluation(string function, string e1, string e2)
    {
        var type = e1[..e1.IndexOf('(', StringComparison.Ordinal)];
        var size = type[3] - '0';
        var results = string.Concat(Enumerable.Range(0, size).Select(i => $"out[{i}] = f32(runtime[{i}]); out[{i + size}] = f32(constant[{i}]);"));
        var data = Execute($$"""
            enable f16;
            @group(0) @binding(0) var<storage, read_write> out: array<f32>;

            @compute @workgroup_size(1)
            fn main() {
                var a = {{e1}};
                var b = {{e2}};
                let runtime = {{function}}(a, b);
                const constant = {{function}}({{e1}}, {{e2}});
                {{results}}
            }
            """, size * 8);
        var values = Enumerable.Range(0, size * 2).Select(i => BitConverter.ToSingle(data, i * 4)).ToArray();
        Assert.Equal(values[size..], values[..size]);
        Assert.Contains(values, value => value != 0);
    }

    [Theory]
    [InlineData("reflect(a, a)")]
    [InlineData("cross(a, a.yzx)")]
    public void Execute_AVectorThatCannotBeRepresentedIsZero(string expression)
    {
        var data = Execute($$"""
            @group(0) @binding(0) var<storage, read_write> out: array<f32>;

            @compute @workgroup_size(1)
            fn main() {
                var a = vec3f(1e30, 2e30, 1);
                let v = {{expression}};
                out[0] = v.x;
                out[1] = v.y;
                out[2] = v.z;
                out[3] = 1;
            }
            """, 16);
        Assert.Equal([0f, 0f, 0f, 1f], Enumerable.Range(0, 4).Select(i => BitConverter.ToSingle(data, i * 4)));
    }

    // The smallest budget with which the statement runs 100 times
    private static long CountSteps(string statement)
    {
        var source = $$"""
            @group(0) @binding(0) var<storage, read_write> out: array<f32>;

            @compute @workgroup_size(1)
            fn main() {
                var x = out[0];
                for (var i = 0; i < 100; i++) {
                    {{statement}}
                }

                out[0] = x;
            }
            """;
        var (low, high) = (0L, 10_000_000L);
        while (low + 1 < high)
        {
            var middle = (low + high) / 2;
            try
            {
                Execute(source, 4, middle);
                high = middle;
            }
            catch (WebGpu.ShaderBudgetExceededException)
            {
                low = middle;
            }
        }

        return high;
    }

    [Theory]
    [InlineData("sin(x)")]
    [InlineData("f32(i)")]
    [InlineData("x * 2")]
    public void Execute_TheExpressionsAreCountedInTheBudget(string term)
    {
        var empty = CountSteps("");
        var one = CountSteps($"x = {term};") - empty;
        var many = CountSteps($"x = {string.Join(" + ", Enumerable.Repeat(term, 1000))};") - empty;

        // A statement counts at least as one
        Assert.Equal(100, one);
        Assert.InRange(many, 300 * one, 3000 * one);
    }

    [Fact]
    public void Execute_BitcastsTheF16VectorsToThemselves()
    {
        // The bitcast to the same type keeps the infinite component and the other ones
        var data = Execute("""
            enable f16;
            @group(0) @binding(0) var<storage, read_write> out: array<f32>;

            @compute @workgroup_size(1)
            fn main() {
                let infinity = f16(1) / f16(out[1]);
                let v = bitcast<vec4<f16>>(vec4<f16>(infinity, 1, 2, 3));
                out[0] = f32(v.y + v.z + v.w);
            }
            """, 8);
        Assert.Equal(6f, BitConverter.ToSingle(data, 0));
    }

    // Each structure has two members of the previous one: the last one contains 2^depth values
    private static string CreateNestedStructs(int depth)
        => "struct S0 { a: u32 }\n" + string.Concat(Enumerable.Range(1, depth).Select(static i => $"struct S{i} {{ a: S{i - 1}, b: S{i - 1} }}\n"));

    [Theory]
    [InlineData("@group(0) @binding({0}) var<storage, read_write> v{0}: S28;")]
    [InlineData("@group(0) @binding({0}) var<storage> v{0}: S28;")]
    [InlineData("@group(0) @binding({0}) var<uniform> v{0}: S28;")]
    [InlineData("fn f{0}(p: ptr<private, S28>) {{ }}")]
    [InlineData("fn f{0}(p: ptr<function, S28>) -> u32 {{ return (*p).a.b.a.a0; }}")]
    public void DeeplyNestedStructures_AreVisitedOnce(string declaration)
    {
        // Visiting the members of the nested structures again at each use would take minutes
        var declarations = string.Concat(Enumerable.Range(0, 40).Select(i => string.Format(System.Globalization.CultureInfo.InvariantCulture, declaration, i) + "\n"));
        CompileOk(CreateNestedStructs(28) + declarations.Replace(".a.b.a.a0", string.Concat(Enumerable.Repeat(".b", 28)) + ".a", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("const x = S28();", "components")]
    [InlineData("fn f() { var x: S28; }", "bytes")]
    [InlineData("var<private> x: S28; @compute @workgroup_size(1) fn main() { _ = x.a; }", "bytes")]
    public void DeeplyNestedStructures_AreTooLargeForTheVariables(string source, string message)
        => Assert.Contains(message, CompileError(CreateNestedStructs(28) + source).Text, StringComparison.Ordinal);

    [Fact]
    public void DeeplyNestedStructures_AreTooLarge()
        => Assert.Contains("is too large", CompileError(CreateNestedStructs(60) + "@group(0) @binding(0) var<storage, read_write> v: S60;").Text, StringComparison.Ordinal);

    [Fact]
    public void Execute_TheZeroValueOfANestedStructure()
    {
        var data = Execute(CreateNestedStructs(3) + """
            @group(0) @binding(0) var<storage, read_write> out: array<u32>;
            var<private> zero: S3;

            @compute @workgroup_size(1)
            fn main() {
                var s = S3();
                s.a.b.a.a = 3;
                zero.b.b.b.a = 5;
                let constant = S3();
                out[0] = s.a.b.a.a;
                out[1] = s.b.b.a.a + s.a.a.a.a + zero.a.b.b.a + constant.a.b.a.a + constant.b.b.b.a;
                out[2] = zero.b.b.b.a;
            }
            """, 12);
        Assert.Equal([3, 0, 5], Enumerable.Range(0, 3).Select(i => BitConverter.ToInt32(data, i * 4)));
    }

    [Fact]
    public void TheUsesOfAConstantShareItsConvertedValue()
    {
        // The constant has 16,384 components: each conversion would allocate megabytes
        _ = GetAllocatedBytes(1);
        var one = GetAllocatedBytes(1);
        var many = GetAllocatedBytes(200);
        Assert.InRange(many - one, 0, 2_000_000);

        static long GetAllocatedBytes(int uses)
        {
            var source = CreateLargeConstant() + $$"""
                @group(0) @binding(0) var<storage, read_write> out: array<f32>;

                @compute @workgroup_size(1)
                fn main() { var i = u32(out[0]); {{string.Concat(Enumerable.Repeat("_ = d[i][i][i][i];", uses))}} let x = d; let y = d; let z = d; out[1] = f32(x[1][i][3][i] + y[i][i][i][1] + z[i][i][i][2]); }
                """;
            var before = GC.GetAllocatedBytesForCurrentThread();
            var module = CompileOk(source);
            _ = WebGpu.ShaderCompiler.Compile(module.FindEntryPoint(name: null, WgslShaderStage.Compute)!, WgslOverrideValues.Empty);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    private static string CreateLargeConstant()
        => $"const a = array({string.Join(',', Enumerable.Repeat("vec4(1, 2, 3, 4)", 16))}); const b = array({string.Join(',', Enumerable.Repeat("a", 16))}); const d = array({string.Join(',', Enumerable.Repeat("b", 16))});";

    [Fact]
    public void Execute_TheUsesOfAConstantConvertItToTheirOwnType()
    {
        var data = Execute("""
            const a = array(1, 2, 3);
            const b = array(a, a);
            @group(0) @binding(0) var<storage, read_write> out: array<f32>;

            @compute @workgroup_size(1)
            fn main() {
                let i = u32(out[0]) + 1;
                let integers: array<array<u32, 3>, 2> = b;
                let floats: array<array<f32, 3>, 2> = b;
                var variable: array<array<f32, 3>, 2> = b;
                variable[0][1] = 20;
                out[1] = f32(integers[i][i] / 4) + f32(b[i][i] + a[i]);
                out[2] = floats[i][i] / 4 + variable[1][i] + variable[0][i];
                out[3] = floats[0][i];
            }
            """, 16);
        Assert.Equal([4f, 22.5f, 2f], Enumerable.Range(1, 3).Select(i => BitConverter.ToSingle(data, i * 4)));
    }

    [Theory]
    [InlineData("var<private> g{0}: u32; fn f{0}() {{ {1} g{0} = 1; }}", "f{0}();", "@compute @workgroup_size(1) fn main{0}() {{ f999(); }}", 4)]
    [InlineData("fn f{0}(p: ptr<storage, buffer, read_write>) {{ {1} _ = bufferView<vec4u>(p, 0); }}", "f{0}(p);", "", 0)]
    public void ALongChainOfCalls_UsesAMemoryProportionalToItsLength(string function, string call, string entryPoint, int entryPoints)
    {
        // The alias analysis runs without the unrestricted_aliasing language feature
        var options = new WgslCompileOptions { LanguageFeatures = [.. WgslCompileOptions.SupportedLanguageFeatures.Where(static feature => feature != "unrestricted_aliasing")] };
        _ = GetAllocatedBytes(10);
        var small = GetAllocatedBytes(1000);
        var large = GetAllocatedBytes(4000);
        Assert.InRange(large, 0, small * 8);

        long GetAllocatedBytes(int length)
        {
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            var source = string.Concat(Enumerable.Range(0, length).Select(i => string.Format(culture, function, i, i == 0 ? "" : string.Format(culture, call, i - 1)) + "\n"))
                + (length > 999 ? string.Concat(Enumerable.Range(0, entryPoints).Select(i => string.Format(culture, entryPoint, i))) : "");
            var before = GC.GetAllocatedBytesForCurrentThread();
            CompileOk(source, options);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    [Theory]
    [InlineData("", "fn f{0}() {{ {1} }}", "f{0}();", "@compute @workgroup_size(1) fn main{0}() {{ f{1}(); }}")]
    [InlineData("var<private> g: u32; fn use() { g = 1; }", "fn f{0}() {{ use(); {1} }}", "f{0}();", "@compute @workgroup_size(1) fn main{0}() {{ f{1}(); }}")]
    [InlineData("var<private> g: u32;", "fn f{0}(p: ptr<private, u32>) {{ *p = 1; {1} }}", "f{0}(&g);", "")]
    public void ManyWalksOfALongChainOfCalls_UseAMemoryProportionalToItsLength(string declarations, string function, string call, string entryPoint)
    {
        var options = new WgslCompileOptions { LanguageFeatures = [.. WgslCompileOptions.SupportedLanguageFeatures.Where(static feature => feature != "unrestricted_aliasing")] };
        _ = GetAllocatedBytes(10);
        var small = GetAllocatedBytes(500);
        var large = GetAllocatedBytes(2000);
        Assert.InRange(large, 0, small * 8);

        long GetAllocatedBytes(int length)
        {
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            var source = declarations + string.Concat(Enumerable.Range(0, length).Select(i => string.Format(culture, function, i, i == 0 ? "" : string.Format(culture, call, i - 1)) + "\n"))
                + string.Concat(Enumerable.Range(0, length).Select(i => string.Format(culture, entryPoint, i, length - 1)));
            var before = GC.GetAllocatedBytesForCurrentThread();
            _ = WgslCompiler.Compile(source, options);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    [Theory]
    [InlineData("refract(vec3f({0} + 0.6, 0, 0.8), vec3f(0, 0.1, -1), {0} + 0.7).xyzz")]
    [InlineData("1 + refract(vec3f({0} + 0.6, 0, 0.1), vec3f(0, 0, 1), {0} + 5).xyzz")]
    [InlineData("vec4f(refract(vec2h({0}h + 0.6h, 0.8h), vec2h(0, -1h), 0.3h).xyxy)")]
    [InlineData("(transpose(mat3x4f({0} + 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12)) * vec4f(1, 10, 100, 1000)).xyzz")]
    [InlineData("vec4f(determinant(mat2x2f({0} + 1, 2, 3, 5)), determinant(mat3x3f({0} + 2, 1, 3, 4, 7, 5, 6, 0, 9)), determinant(mat4x4f({0} + 2, 1, 3, 4, 7, 5, 6, 0, 9, 1, 2, 8, 3, 3, 1, 7)), 0)")]
    [InlineData("vec4f(frexp(vec2f({0} + 6, -0.1)).fract, vec2f(frexp(vec2f({0} + 6, -0.1)).exp))")]
    [InlineData("vec4f(vec2f(frexp(vec2h({0}h + 6h, -0.1h)).fract), vec2f(frexp(vec2h({0}h + 6h, -0.1h)).exp))")]
    [InlineData("vec4f(modf(vec2f({0} + 6.25, -1.5)).fract, modf(vec2f({0} + 6.25, -1.5)).whole)")]
    [InlineData("vec4f(extractBits(vec4i(-16, 7, 240, -1) + i32({0}), 4u, 4u + u32({0})))")]
    [InlineData("vec4f(extractBits(vec4u(16, 7, 240, 4294967295) + u32({0}), 4u, 28u))")]
    [InlineData("vec4f(insertBits(vec4i(-16, 7, 240, -1) + i32({0}), vec4i(1, 2, 3, 4), 2u, 3u))")]
    [InlineData("vec4f(vec4u(dot4U8Packed(0x01020304u + u32({0}), 0x01010101u), u32(-dot4I8Packed(0xFFFFFFFFu, 0x01010101u + u32({0}))), pack2x16float(vec2f({0} + 1, -2)) >> 8u, 1))")]
    [InlineData("unpack4x8snorm(pack4x8snorm(vec4f({0} - 1, 0.25, 0.5, 2)))")]
    [InlineData("unpack4x8unorm(pack4x8unorm(vec4f({0} - 1, 0.25, 0.5, 2)))")]
    [InlineData("vec4f(unpack4xI8(pack4xI8(vec4i(i32({0}) - 1, 300, 5, -128))))")]
    [InlineData("vec4f(unpack4xU8(pack4xU8Clamp(vec4u(u32({0}) + 1, 300, 5, 255))))")]
    [InlineData("vec4f(unpack4xI8(pack4xI8Clamp(vec4i(i32({0}) + 1, 300, -300, 5))) + vec4i(unpack4xU8(pack4xU8(vec4u(u32({0}) + 1, 300, 5, 255)))))")]
    [InlineData("vec4f(unpack2x16snorm(pack2x16snorm(vec2f({0} - 0.3, 2))), unpack2x16unorm(pack2x16unorm(vec2f({0} + 0.3, -2))))")]
    [InlineData("unpack2x16float(pack2x16float(vec2f({0} + 0.3, -2000))).xyxy")]
    public void Execute_ComputesTheValueOfTheConstantExpression(string expression)
    {
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        var source = $$"""
            enable f16;
            @group(0) @binding(0) var<storage, read_write> out: array<vec4f>;

            @compute @workgroup_size(1)
            fn main() {
                const expected = {{string.Format(culture, expression, "0.0").Replace("0.0h", "0h", StringComparison.Ordinal)}};
                let zero = out[2].x;
                {{(expression.Contains("{0}h", StringComparison.Ordinal) ? "let zeroh = f16(zero);" : "")}}
                out[0] = expected;
                out[1] = {{string.Format(culture, expression, "zero")}};
            }
            """;
        var data = Execute(source, 48);
        Assert.Equal(data[..16], data[16..32]);
        Assert.Contains(data[..16], static value => value != 0);
    }

    [Theory]
    [InlineData("refract(vec3f(3e38, 0, 1), vec3f(3e38, 0, 1), out[0]).x + 1")]
    [InlineData("determinant(mat2x2f(3e38, 0, 0, out[0] + 3e38)) + 1")]
    [InlineData("frexp(1 / out[0]).fract + 1")]
    [InlineData("modf(vec2f(1.5, 1 / out[0])).whole.x + 1")]
    [InlineData("f32(pack2x16float(vec2f(out[0] + 1, 1e6))) + 1")]
    [InlineData("unpack2x16float(u32(out[0]) + 0x7C003C00u).x + 1")]
    public void Execute_TheValuesThatCannotBeRepresentedAreZero(string expression)
    {
        var data = Execute($$"""
            @group(0) @binding(0) var<storage, read_write> out: array<f32>;

            @compute @workgroup_size(1)
            fn main() { out[1] = {{expression}}; }
            """, 8);
        Assert.Equal(1f, BitConverter.ToSingle(data, 4));
    }

    [Theory]
    [InlineData("x += refract(vec3f(x, 0, 1), vec3f(0, 1, 0), 0.5).x;")]
    [InlineData("x += (transpose(mat2x2f(x, 1, 2, 3)) * vec2f(1, 0)).y;")]
    [InlineData("x += determinant(mat4x4f(x, 1, 2, 3, 4, 5, 6, 7, 8, 9, 1, 2, 3, 4, 5, 6));")]
    [InlineData("x += frexp(x).fract + modf(x).whole;")]
    [InlineData("x += unpack4x8unorm(pack4x8unorm(vec4f(x))).x;")]
    [InlineData("x += f32(extractBits(i, 2u, 3u) + insertBits(i, 1, 2u, 3u) + dot4I8Packed(u32(i), 1u));")]
    public void Execute_TheBuiltinFunctionsDoNotAllocate(string statement)
    {
        // A fragment shader runs them for each pixel
        var source = $$"""
            @group(0) @binding(0) var<storage, read_write> out: array<f32>;

            @compute @workgroup_size(1)
            fn main() {
                var x = out[0];
                for (var i = 0; i < 20000; i++) { {{statement}} }
                out[1] = x;
            }
            """;
        _ = Execute(source, 8);
        var before = GC.GetAllocatedBytesForCurrentThread();
        _ = Execute(source, 8);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 1_000_000);
    }

    [Fact]
    public void EntryPoints_UseTheDeclarationsOfTheFunctionsTheyCall()
    {
        var unit = CompileOk("""
            requires unrestricted_pointer_parameters;
            var<private> a: u32;
            var<private> b: u32;
            var<private> c: u32;
            override o = 2u;
            @group(0) @binding(0) var<storage, read_write> data: buffer;
            @group(0) @binding(1) var s: sampler;
            @group(0) @binding(2) var t: texture_2d<f32>;
            fn view(p: ptr<storage, buffer, read_write>) { _ = bufferView<vec4u>(p, 0); _ = bufferView<array<u32, 16>>(p, 0); }
            fn first() { a = o; third(); }
            fn second() { b = 1; view(&data); }
            fn third() { b = 2; second(); _ = textureSampleLevel(t, s, vec2f(), 0); }
            fn unused() { c = 1; }

            @compute @workgroup_size(1)
            fn main() { second(); first(); }

            @compute @workgroup_size(1)
            fn other() { c = 1; }
            """).Unit!;
        var functions = unit.Declarations.OfType<WgslFunctionDeclaration>().ToDictionary(static function => function.Name, StringComparer.Ordinal);
        var uses = functions["main"].TransitiveUses;
        Assert.Equal("b data a o t s", string.Join(' ', uses.Globals.Select(static global => global.Name)));
        Assert.Equal(64L, Assert.Single(uses.BufferViewSizes).Value);
        Assert.Equal("t s", string.Join(' ', uses.TextureSamplerPairs.Select(static pair => pair.Texture.Name + " " + pair.Sampler.Name)));
        Assert.Equal("t", Assert.Single(uses.SampledTextures).Name);
        Assert.False(uses.SamplesTextureParameter);
        Assert.Equal("c", Assert.Single(functions["other"].TransitiveUses.Globals).Name);
        Assert.Equal(2, functions["view"].GetBufferViews(0).Count());
    }

    [Fact]
    public void Overrides_AreEvaluatedInTheOrderOfTheirDependencies()
    {
        foreach (var source in (string[])["override a = b + c; override b: f32 = c * 2; override c: f32 = 2;", "override c: f32 = 2; override b: f32 = c * 2; override a = b + c;", "override b: f32 = c * 2; override a = b + c; override c: f32 = 2;"])
        {
            var unit = CompileOk(source).Unit!;
            Assert.Equal("6 4 2", Resolve(unit, []));
            Assert.Equal("15 10 5", Resolve(unit, [new("c", 5)]));
            Assert.Equal("9 7 2", Resolve(unit, [new("b", 7)]));
        }

        static string Resolve(WgslTranslationUnit unit, KeyValuePair<string, double>[] constants)
        {
            var (values, error) = WgslOverrideValues.Resolve(unit, constants, used: null);
            Assert.Null(error);
            return string.Join(' ', unit.Declarations.OfType<WgslValueDeclaration>().OrderBy(static declaration => declaration.Name, StringComparer.Ordinal).Select(declaration => ((WgslScalarConst)values!.Get(declaration)!).Float));
        }
    }

    [Theory]
    [InlineData("f32", "f32(sign(n))")]
    [InlineData("f32", "f32(sign(vec2(n, -3)).y) + 1")]
    [InlineData("f16", "f32(sign(n))")]
    [InlineData("f16", "f32(sign(vec3(1, n, -3)).z) + 1")]
    public void Execute_TheSignOfANaNIsAValue(string type, string expression)
    {
        // The value of sign(NaN) is indeterminate (https://gpuweb.github.io/gpuweb/wgsl/#indeterminate-values): the other
        // components and the next statements are not
        var data = Execute($$"""
            enable f16;
            @group(0) @binding(0) var<storage, read_write> v: array<f32>;

            @compute @workgroup_size(1)
            fn main() {
                let z = {{type}}(v[0]);
                let n = z / z;
                v[1] = {{expression}};
                v[2] = f32(sign({{type}}(-2) + z) + 10 * sign(z + 7) + 100 * sign(z));
                v[3] = 5;
            }
            """, 16);
        Assert.Equal(0f, BitConverter.ToSingle(data, 4));
        Assert.Equal(9f, BitConverter.ToSingle(data, 8));
        Assert.Equal(5f, BitConverter.ToSingle(data, 12));
    }

    [Fact]
    public void Execute_BitcastsTheF16VectorsWithInfinities()
    {
        // The components that are not infinite keep their value, at runtime the result of a bitcast may be infinite
        var data = Execute("""
            enable f16;
            @group(0) @binding(0) var<storage, read_write> out: array<f32>;

            @compute @workgroup_size(1)
            fn main() {
                let halves = bitcast<vec2<f16>>(u32(out[2]) + 0x7C003C00u);
                out[0] = f32(halves.x);
                out[1] = bitcast<f32>(bitcast<u32>(vec2<f16>(f16(2), halves.y)));
            }
            """, 12);
        Assert.Equal(1f, BitConverter.ToSingle(data, 0));
        Assert.Equal(0x7C004000u, BitConverter.ToUInt32(data, 4));
    }

    [Theory]
    [InlineData("out[0] = 1.5 + out[1];", 1.5f)]
    [InlineData("let m = mat2x2f(1, 2, 3, 4); out[0] = (m * vec2f(1, 1)).y;", 6f)]
    [InlineData("var x = 5; bump(&x); out[0] = f32(x);", 7f)]
    [InlineData("var s = 0; switch (i32(out[1]) + 7) { case 1, 2: { s = 1; } case 7: { s = 2; } default: { s = 3; } } out[0] = f32(s);", 2f)]
    [InlineData("let zero = i32(out[1]); out[0] = f32(9 / zero);", 9f)]
    [InlineData("out[0] = select(1.0, 2.0, out[1] < 1);", 2f)]
    [InlineData("var p = Pair(1.5, vec2f(2, 3)); p.b.y = 8; out[0] = p.a + p.b.y;", 9.5f)]
    [InlineData("out[0] = dot(vec3f(1, 2, out[1] + 3), vec3f(4, 5, 6));", 32f)]
    [InlineData("out[0] = sqrt(out[1] + 16);", 4f)]
    [InlineData("out[0] = faceForward(vec2f(1, -10), vec2f(out[1] + 1, 0), vec2f(-1, 0)).y;", -10f)]
    [InlineData("let big = vec2f(out[1] - 3e38, 0); out[0] = abs(faceForward(vec2f(1, -10), big, big).y);", 10f)]
    [InlineData("counter++; out[0] = f32(counter);", 4f)]
    [InlineData("var values = array<i32, 4>(1, 2, 3, 4); var total = 0; var i = 0; loop { if i >= 4 { break; } total += values[i]; continuing { i++; break if i == 3; } } out[0] = f32(total);", 6f)]
    [InlineData("var total = 0u; for (var i = 0u; i < 10u; i++) { if (i % 2u == 0u) { continue; } total += i; } out[0] = f32(total);", 25f)]
    [InlineData("var i = 0; while (i < 5) { i += 2; } out[0] = f32(i);", 6f)]
    [InlineData("out[0] = f32(u32(out[1] - 1.5));", 0f)]
    [InlineData("out[0] = length(vec2f(3.0, out[1] + 4.0));", 5f)]
    [InlineData("out[0] = f32(i32(out[1] + 3e9));", 2147483520f)]
    [InlineData("out[0] = f32(countOneBits(u32(out[1]) + 7u));", 3f)]
    [InlineData("out[0] = max(out[1], 2.5) + floor(out[1] + 1.75);", 3.5f)]
    [InlineData("out[0] = f32(early(out[1]));", 1f)]
    [InlineData("let v = vec4f(1, 2, 3, 4); let i = u32(out[1]) + 2u; out[0] = v[i] + v.wzyx.x;", 7f)]
    [InlineData("out[0] = determinant(mat2x2f(out[1] + 1, 2, 3, 4));", -2f)]
    [InlineData("out[100] = 1; out[0] = out[100];", 0f)]
    [InlineData("var a = vec3f(1, 2, out[1] + 3); let p = &a; let b = p.zy; out[0] = b.x * 10 + (&a).yx.x;", 32f)]
    [InlineData("var v = vec4f(1, 2, 3, 4); v.wx = vec2f(10, 20); v.zy *= 2; out[0] = v.x * 1000 + v.y * 100 + v.z + v.w;", 20416f)]
    [InlineData("var v = vec4f(1, 2, 3, 4); let p = &v; (*p).yx = p.xy; p.w = p.zw.y + 1; out[0] = v.x * 100 + v.y * 10 + v.w;", 215f)]
    public void Execute_ComputesTheValue(string body, float expected)
    {
        var source = $$"""
            struct Pair { a: f32, b: vec2f }
            @group(0) @binding(0) var<storage, read_write> out: array<f32>;
            var<private> counter: i32 = 3;

            fn bump(p: ptr<function, i32>) { *p += 2; }

            fn early(x: f32) -> i32 {
                if (x == 0) { return 1; }
                return 2;
            }

            @compute @workgroup_size(1)
            fn main() {
                {{body}}
            }
            """;

        var data = Execute(source, 8);
        Assert.Equal(expected, BitConverter.ToSingle(data, 0));
    }

    [Fact]
    public void Execute_ViewsTheBufferAsOtherTypes()
    {
        // The views share the memory of the buffer; the view out of the buffer is an invalid pointer: its writes are dropped
        var data = Execute("""
            struct Header { count: u32, values: array<u32> }
            @group(0) @binding(0) var<storage, read_write> data: buffer;

            fn store(p: ptr<storage, buffer, read_write>, offset: u32, value: u32) {
                *bufferView<u32>(p, offset) = value;
            }

            @compute @workgroup_size(1)
            fn main() {
                let header = bufferArrayView<Header>(&data, 0, 16);
                header.count = arrayLength(&header.values);
                header.values[1] = bufferLength(&data);
                bufferView<vec4u>(&data, 16).zx = vec2u(7, 8);
                store(&data, 12, 9);
                store(&data, 32, 10);
            }
            """, 32);
        Assert.Equal([3u, 0u, 32u, 9u, 8u, 0u, 7u, 0u], Enumerable.Range(0, 8).Select(i => BitConverter.ToUInt32(data, i * 4)));
    }

    [Fact]
    public void Compile_LinearIndexing()
    {
        var module = CompileOk("""
            @compute @workgroup_size(4)
            fn main(@builtin(global_invocation_index) global: u32, @builtin(workgroup_index) group: u32) { }
            """);
        Assert.Equal(2, module.FindEntryPoint("main", WgslShaderStage.Compute)!.Inputs.Count);
        Assert.Contains("linear_indexing", CompileError("""
            @compute @workgroup_size(4)
            fn main(@builtin(workgroup_index) group: u32) { }
            """, new WgslCompileOptions { LanguageFeatures = [] }).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Execute_StoresTheMinimumAndMaximumOf64BitAtomics()
    {
        // The component 1 holds the 32 most significant bits
        var data = Execute("""
            enable atomic_vec2u_min_max;
            @group(0) @binding(0) var<storage, read_write> values: array<atomic<vec2u>, 2>;

            @compute @workgroup_size(1)
            fn main() {
                atomicStoreMax(&values[0], vec2u(5, 1));
                atomicStoreMax(&values[0], vec2u(0xffffffffu, 0));
                atomicStoreMax(&values[1], vec2u(0, 3));
                atomicStoreMin(&values[1], vec2u(7, 2));
                atomicStoreMin(&values[1], vec2u(8, 2));
            }
            """, 16);
        Assert.Equal([5u, 1u, 7u, 2u], Enumerable.Range(0, 4).Select(i => BitConverter.ToUInt32(data, i * 4)));
    }

    [Fact(DisableParallelization = true)] // A test that runs in parallel can evict the module from the cache
    public void Compile_SameSourceAndOptionsReturnTheSameModule()
    {
        // The comment makes the source unique: the other tests do not compile it
        var source = $"// {Guid.NewGuid()}\nstruct S {{ a: vec3<f32>, b: f32 }}\nvar<private> s: S;";
        var first = CompileOk(source);

        Assert.Same(first, CompileOk(source));
        Assert.Same(first, CompileOk(new string(source.AsSpan())));
    }

    [Fact(DisableParallelization = true)] // A test that runs in parallel can evict the module from the cache
    public void Compile_OtherOptionsCompileTheSourceAgain()
    {
        var source = $"// {Guid.NewGuid()}\nenable f16;\nconst a: f16 = 1.5h;";
        var withF16 = CompileOk(source, WgslCompileOptions.AllExtensions);

        Assert.Contains("f16", CompileError(source, WgslCompileOptions.Default).Text, StringComparison.Ordinal);
        Assert.Same(withF16, CompileOk(source, WgslCompileOptions.AllExtensions));
        Assert.NotSame(withF16, Compile(source, new WgslCompileOptions { AllowedExtensions = new(StringComparer.Ordinal) { "f16" }, LanguageFeatures = new(StringComparer.Ordinal) }));
    }

    [Fact(DisableParallelization = true)] // A test that runs in parallel can evict the module from the cache
    public void Compile_FailedModuleIsReturnedAgain()
    {
        var source = $"// {Guid.NewGuid()}\nconst a: i32 = 1.5;";
        var first = Compile(source);

        Assert.False(first.Success);
        Assert.Same(first, Compile(source));
    }

    [Fact]
    public void Compile_SharedModuleHasTheComponentOffsetsOfItsStructures()
    {
        // The offsets are computed on first use: a module returned to other threads has them already
        var module = CompileOk($"// {Guid.NewGuid()}\nstruct S {{ a: vec3<f32>, b: f32, c: array<vec2<f32>, 2>, d: i32 }}\nvar<private> s: S;");
        var structure = ((WgslStructDeclaration)module.Unit!.Declarations.First(declaration => declaration.Name == "S")).Type!;

        Assert.Equal([0, 3, 4, 8], structure.Members.Select(member => member.ComponentOffset));
        Assert.Equal(9, structure.ComponentCount);
    }

    [Fact]
    public void Compile_ManySourcesEvictTheOldestModules()
    {
        var source = $"// {Guid.NewGuid()}\nconst a = 1;";
        var first = CompileOk(source);
        for (var i = 0; i < 300; i++)
        {
            CompileOk($"// {Guid.NewGuid()}\nconst a = {i};");
        }

        var again = CompileOk(source);

        Assert.NotSame(first, again);
        Assert.Equal(first.Messages.Count, again.Messages.Count);
    }
}
