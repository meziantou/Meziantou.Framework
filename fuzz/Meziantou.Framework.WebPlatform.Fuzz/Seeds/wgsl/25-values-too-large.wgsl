const table = array<u32, 65536>();

@group(0) @binding(0) var<storage, read_write> data: array<u32, 8>;

@compute @workgroup_size(1)
fn main() {
    let a = table;
    let b = table;
    let c = table;
    let d = table;
    let e = table;
    data[0] = a[data[1]] + b[data[2]] + c[data[3]] + d[data[4]] + e[data[5]];
}
