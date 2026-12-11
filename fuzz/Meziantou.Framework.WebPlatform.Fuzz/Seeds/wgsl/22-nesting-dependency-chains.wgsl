@group(0) @binding(0) var<storage, read_write> out: array<f32>;
const c0 = c1 + 1;
const c1 = c2 + 1;
const c2 = c3 + 1;
const c3 = 0;
override o0 = o1 + 1;
override o1 = 1i;
alias T0 = T1;
alias T1 = array<T2, 1>;
struct T2 { a: T3 }
alias T3 = array<array<T4, 2>, 1>;
alias T4 = f32;
var<private> nested: T0;
fn f0(v: f32) -> f32 { return f1(v) + 1; }
fn f1(v: f32) -> f32 { return f2(v) + 1; }
fn f2(v: f32) -> f32 { return v; }
@compute @workgroup_size(4) fn main(@builtin(local_invocation_index) i: u32) {
  nested[0].a[0][1] = f0(f32(i));
  var v = vec2f(nested[0].a[0][1]);
  let inferred = array(array(array(v.x), array(v.y)), array(array(1f), array(2f)));
  { { if i < 4 { loop { out[i] = ((((inferred[0][1][0] + 1 + 1 + 1 + 1))) + abs(abs(- - -f32(o0)))) + v.xy.yx.xy.x + c0; break; } } } }
}
