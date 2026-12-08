enable f16;
enable clip_distances;
diagnostic(off, derivative_uniformity);

struct VertexOutput { @builtin(position) position: vec4f, @builtin(clip_distances) clip: array<f32, 2>, @location(0) @interpolate(flat) id: u32 }

@vertex
fn vs(@builtin(vertex_index) vertex: u32) -> VertexOutput {
    let h = vec2h(1.5h, 2.0h);
    var output: VertexOutput;
    output.position = vec4f(f32(h.x), f32(h.y), 0, 1);
    output.clip = array(1.0, -1.0);
    output.id = vertex;
    return output;
}

@fragment
fn fs(input: VertexOutput) -> @location(0) vec4f {
    if (input.id == 0u) { discard; }
    return vec4f(dpdx(input.position.x), 0, 0, 1);
}
