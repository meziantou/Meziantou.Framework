override d: i32 = 1;
const wrapped = 2147483647i + 1i;
const shifted = -1 >> 64u;
const zero = vec2();
@group(0) @binding(0) var<storage, read_write> output: array<i32, 4>;
@group(0) @binding(1) var<storage, read_write> counter: atomic<u32>;

fn divide(x: i32) -> i32 {
  return x / d + x % 3;
}

@compute @workgroup_size(1)
fn main() {
  var v = output[0];
  v /= 2;
  v <<= 1u;
  output[1] = divide(v) + i32(extractBits(u32(v), 2u, 30u));
  output[2] = i32(clamp(f32(v), 1.0, 2.0) + ldexp(f32(v), 3));
  output[3] = wrapped + shifted + zero.x;
  atomicLoad(&counter);
}
