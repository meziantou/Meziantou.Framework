enable subgroup_size_control;
diagnostic(off, subgroup_uniformity);

@group(0) @binding(0) var<storage, read_write> out : array<u32>;

override S : u32 = 4;

@compute @workgroup_size(8) @subgroup_size(S)
fn main(@builtin(local_invocation_index) i : u32, @builtin(subgroup_invocation_id) id : u32, @builtin(subgroup_size) size : u32, @builtin(subgroup_id) group : u32, @builtin(num_subgroups) count : u32) {
  var odd = 0u;
  if (i % 2u == 1u) {
    odd = subgroupAdd(1u);
  }

  let base = (i * 8u) % 64u;
  out[base] = id + group * 1000u + size * 100u + count;
  out[base + 1u] = subgroupExclusiveAdd(i) + subgroupInclusiveMul(i + 1u);
  out[base + 2u] = subgroupBallot(i % 3u == 0u).x;
  out[base + 3u] = subgroupShuffleXor(i, 1u) + subgroupShuffleUp(i, 1u) + subgroupShuffleDown(i, 2u) + subgroupShuffle(i, 3u);
  out[base + 4u] = select(0u, 1u, subgroupElect()) + subgroupBroadcastFirst(i) + subgroupBroadcast(i, 1u);
  out[base + 5u] = quadSwapX(i) + quadSwapY(i) + quadSwapDiagonal(i) + quadBroadcast(i, 2u);
  out[base + 6u] = subgroupMin(i) + subgroupMax(i) + subgroupAnd(i) + subgroupOr(i) + subgroupXor(i);
  out[base + 7u] = odd + select(0u, 1u, subgroupAll(i < 4u)) + select(0u, 2u, subgroupAny(i == 3u));
}

@fragment
fn fs(@builtin(position) position : vec4f, @builtin(subgroup_invocation_id) id : u32, @builtin(subgroup_size) size : u32) -> @location(0) vec4u {
  let linear = u32(position.x) + u32(position.y) * 16u;
  return vec4u(subgroupBroadcastFirst(linear), quadSwapX(linear), size + id, subgroupBallot(true).x);
}
