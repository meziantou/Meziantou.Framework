override index: i32 = 1;
const zero = 0i;

struct Output {
  @align(16) values: array<i32, 4>,
  @size(16) flag: u32,
}

struct VertexOut {
  @builtin(position) @invariant position: vec4f,
  @location(0) @interpolate(linear, sample) value: vec4f,
}

@group(0) @binding(0) var<storage, read_write> output: Output;

@vertex
fn vs(@builtin(vertex_index) i: u32) -> VertexOut {
  var out: VertexOut;
  out.position = vec4f(f32(i), 0.0, 0.0, 1.0);
  out.value = vec4f(1.0);
  return out;
}

@compute @workgroup_size(1)
fn main() {
  let skipped = false && (1 / zero) == 0;
  let taken = true || sqrt(-1.0) == 0.0;
  output.values[index] = select(0, 1, skipped || taken);
}
