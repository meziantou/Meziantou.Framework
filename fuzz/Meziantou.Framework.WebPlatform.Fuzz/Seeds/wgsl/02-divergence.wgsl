@group(0) @binding(0) var<storage, read_write> out: array<u32>;

fn classify(x: u32) -> u32 {
    if (x % 3u == 0u) { return 100u; }
    var steps = 0u;
    var v = x;
    while (v != 1u) {
        if (v % 2u == 0u) { v /= 2u; } else { v = 3u * v + 1u; }
        steps++;
    }
    return steps;
}

@compute @workgroup_size(8)
fn main(@builtin(global_invocation_id) id: vec3u) {
    let x = id.x + 1u;
    switch (x % 4u) {
        case 0u: { out[id.x] = classify(x) + 1000u; }
        default: { out[id.x] = classify(x); }
    }
}
