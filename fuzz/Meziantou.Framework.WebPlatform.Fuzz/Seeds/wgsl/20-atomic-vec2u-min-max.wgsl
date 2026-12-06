enable atomic_vec2u_min_max;

struct Range { low : atomic<vec2u>, high : atomic<vec2u> }

@group(0) @binding(0) var<storage, read_write> ranges : array<Range, 4>;

@compute @workgroup_size(4)
fn main(@builtin(global_invocation_id) id : vec3u) {
  let value = vec2u(id.x * 3163u, id.x ^ 2u);
  atomicStoreMin(&ranges[id.x % 4u].low, value);
  atomicStoreMax(&ranges[id.x % 4u].high, value);
}
