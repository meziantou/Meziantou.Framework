@group(0) @binding(0) var<storage, read_write> data: array<u32, 32>;

const table = array<u32, 65536>();

fn copy(values: array<u32, 32>) -> array<u32, 32> {
    return values;
}

@compute @workgroup_size(4)
fn main(@builtin(local_invocation_index) index: u32) {
    var sum = 0u;
    for (var i = 0u; i < 100u; i++) {
        let values = copy(data);
        sum += values[i % 32u] + table[i];
    }

    data[index] = sum;
}
