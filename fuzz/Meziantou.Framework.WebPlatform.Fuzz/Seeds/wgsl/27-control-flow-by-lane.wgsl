@group(0) @binding(0) var<storage, read_write> out: array<u32, 16>;

fn step(x: u32) -> u32 {
    if (x % 3u == 0u) { return x + 1u; }
    for (var i = 0u; i < x; i++) {
        switch (i + x) {
            case 2u, 5u: { continue; }
            case 7u: { return i; }
            default: { if (i > 3u || x == 1u && i != 0u) { break; } }
        }
    }
    return x / 2u;
}

@compute @workgroup_size(4)
fn main(@builtin(local_invocation_index) id: u32) {
    var x = id * 5u;
    loop {
        x = step(step(x)) + 1u;
        if (x > 6u) { continue; }
        out[id] += x;
        continuing {
            x++;
            break if x > 9u;
        }
    }
    while (x > id) { x -= 2u; if (x < 3u) { break; } }
    out[id + 4u] = x;
    out[id + 8u] = u32(length(cross(vec3f(1, f32(id), 2), reflect(vec3f(0.5, 1, f32(x)), vec3f(0, 1, 0)))));
}
