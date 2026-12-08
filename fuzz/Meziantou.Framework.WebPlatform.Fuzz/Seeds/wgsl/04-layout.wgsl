struct S { a: f32, b: vec3<f32>, c: f32, @align(16) d: f32, @size(8) e: f32, f: mat3x3<f32>, g: array<vec2<f32>, 3> }
@group(0) @binding(0) var<storage> s: S;
@group(0) @binding(1) var<uniform> u: vec4u;
@group(0) @binding(2) var<storage, read_write> out: array<f32, 4>;

@compute @workgroup_size(1)
fn main() {
    let m = mat2x2f(1, 2, 3, 4);
    out[0] = (m * vec2f(1, 1)).y + s.f[1].z + f32(u.x);
    var p = s.g;
    p[1].y = 8;
    out[1] = p[1].y + dot(vec3f(1, 2, 3), s.b);
}
