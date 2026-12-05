const a = 0x1p4;
const b = 0x1.8p1f;
const c = array<array<i32, 2>, 2>(array(1, 2), array(3, 4));
const d = vec3(1.0, 2.0, 3.0).zyx * 2;
const_assert c[1][0] == 3;
alias V = vec4<f32>;
@id(3) override scale: f32 = 1.0;
override offset = scale * 2;

@group(0) @binding(0) var<storage, read_write> out: array<f32>;

@compute @workgroup_size(2)
fn main(@builtin(local_invocation_index) i: u32) {
    out[i] = a + b + d.x + offset + V(1).w + f32(countOneBits(0xF0u)) + bitcast<f32>(0x3f800000u);
}
