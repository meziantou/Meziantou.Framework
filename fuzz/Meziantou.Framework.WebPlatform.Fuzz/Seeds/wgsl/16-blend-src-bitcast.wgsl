enable f16;
enable dual_source_blending;

struct Output {
    @location(0) @blend_src(0) color: vec4f,
    @location(0) @blend_src(1) blend: vec4f,
}

@group(0) @binding(0) var t: texture_2d<f32>;
@group(0) @binding(1) var<storage, read_write> data: array<vec4<f16>>;

@diagnostic(off, derivative_uniformity)
@fragment
fn main(@builtin(position) position: vec4f) -> Output {
    var a = vec3f(1, 2, 3);
    let p = &a;
    let v = bitcast<vec4<f16>>(data[0]);
    let texel = textureLoad(t, vec2u(position.xy), 0);
    return Output(texel + vec4f(p.zyx, f32(v.x)), vec4f((&a).xy, ldexp(vec2f(1), vec2i(2))));
}
