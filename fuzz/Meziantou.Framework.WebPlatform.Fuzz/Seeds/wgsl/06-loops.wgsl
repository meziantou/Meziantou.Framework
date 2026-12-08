@group(0) @binding(0) var<storage, read_write> out: array<i32>;

fn bump(p: ptr<function, i32>) { *p += 2; }

@compute @workgroup_size(4)
fn main() {
    var values = array<i32, 4>(1, 2, 3, 4);
    var total = 0;
    var i = 0;
    loop {
        if i >= 4 { break; }
        total += values[i];
        continuing {
            i++;
            break if i == 3;
        }
    }

    var x = 5;
    bump(&x);
    let zero = out[1];
    out[0] = total + x + 9 / zero + 9 % zero;
}
