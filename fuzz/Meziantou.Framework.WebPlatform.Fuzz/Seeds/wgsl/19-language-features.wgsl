struct S { a : vec4u, b : array<u32> }

@group(0) @binding(0) var<storage, read_write> data : buffer;
@group(0) @binding(1) var<storage, read_write> fixed : buffer<64>;
@group(0) @binding(2) var t : texture_2d<f32>;
var<workgroup> shared_data : buffer<32>;

fn write(p : ptr<storage, buffer, read_write>, offset : u32) {
  *bufferView<u32>(p, offset) = bufferLength(p);
}

@compute @workgroup_size(2, 2)
fn main(@builtin(global_invocation_index) gi : u32, @builtin(workgroup_index) wi : u32) {
  var v = vec4u(1, 2, 3, 4);
  v.zx = vec2u(5, 6);
  v.yw += vec2u(gi, wi);
  let texture = t;
  let size = textureDimensions(texture);
  let s = bufferArrayView<S>(&data, 0, 32);
  (*s).a = v;
  (*s).b[0] = size.x + arrayLength(&(*s).b);
  write(&data, 16);
  bufferView<vec4u>(&fixed, 16).xy = vec2u(7, 8);
  (*bufferView<array<u32, 8>>(&shared_data, 0))[gi % 8] = wi;
}

@fragment
fn fs() -> @builtin(frag_depth, less) f32 {
  return 0.5;
}
