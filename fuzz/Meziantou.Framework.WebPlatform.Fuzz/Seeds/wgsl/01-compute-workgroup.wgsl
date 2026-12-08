struct Data { count: atomic<u32>, values: array<u32> }
@group(0) @binding(0) var<storage, read_write> data: Data;
var<workgroup> scratch: array<u32, 64>;

fn square(x: u32) -> u32 { return x * x; }

@compute @workgroup_size(64)
fn main(@builtin(local_invocation_index) index: u32, @builtin(global_invocation_id) id: vec3u) {
    scratch[index] = index;
    workgroupBarrier();
    var sum = 0u;
    for (var i = 0u; i < 64u; i++) {
        if (i % 2u == 0u) { continue; }
        sum += scratch[i];
        if (i > 60u) { break; }
    }

    atomicAdd(&data.count, 1u);
    if (id.x < arrayLength(&data.values)) {
        data.values[id.x] = square(id.x) + sum;
    }
}
