struct Output { @builtin(position) position: vec4f, @location(0) color: vec3f, @location(1) uv: vec2f }

@group(0) @binding(0) var source: texture_2d<f32>;
@group(0) @binding(1) var linear: sampler;

@vertex
fn vs(@location(0) position: vec2f, @location(1) color: vec3f, @builtin(vertex_index) vertex: u32) -> Output {
    let uv = vec2f(f32((vertex << 1u) & 2u), f32(vertex & 2u));
    return Output(vec4f(position, 0, 1), color, uv);
}

@fragment
fn fs(input: Output, @builtin(front_facing) front: bool) -> @location(0) vec4f {
    let sampled = textureSample(source, linear, input.uv);
    let loaded = textureLoad(source, vec2u(input.position.xy) / 2u, 0);
    return select(sampled, loaded, front) * vec4f(input.color, fwidth(input.uv.x));
}
