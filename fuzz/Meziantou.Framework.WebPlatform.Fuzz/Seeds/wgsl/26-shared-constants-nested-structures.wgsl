struct S0 { a: u32 }
struct S1 { a: S0, b: S0 }
struct S2 { a: S1, b: S1 }
struct S3 { a: S2, b: S2 }
override first = second + third;
override second: f32 = third * 2;
override third: f32 = 2;
const row = array(1, 2, 3);
const table = array(row, row);
@group(0) @binding(0) var<storage, read_write> out: array<f32>;
@group(0) @binding(1) var<storage, read_write> nested: S3;
var<private> zero: S3;
fn f0() { zero.a.b.a.a = 1; }
fn f1() { f0(); nested.a.a.b.a += 1; }
fn f2() { f0(); f1(); }

@compute @workgroup_size(1)
fn main() {
    f2();
    let i = u32(out[0]) % 2;
    let nan = out[0] / out[0];
    out[1] = f32(table[i][i] + row[i]) + first;
    out[2] = sign(nan);
    out[3] = f32(zero.a.b.a.a + S3().b.b.b.a);
}
