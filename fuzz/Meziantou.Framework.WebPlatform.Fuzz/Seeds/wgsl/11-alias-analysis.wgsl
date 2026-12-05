struct S { a: i32, b: i32 }
var<private> x: array<i32, 4>;
var<private> s: S;
var<workgroup> w: atomic<i32>;

fn write(p: ptr<private, i32>) { *p = 1; }
fn read(p: ptr<private, i32>) -> i32 { return *p + 1; }
fn pair(a: ptr<private, i32>, b: ptr<private, i32>) { let c = &*a; write(c); _ = read(b); }
fn element(a: ptr<private, array<i32, 4>>, b: ptr<private, array<i32, 4>>) { pair(&(*a)[0], &(*b)[1]); }
fn atomics(a: ptr<workgroup, atomic<i32>>, b: ptr<workgroup, atomic<i32>>) { atomicStore(a, 1); _ = atomicLoad(b); }

@compute @workgroup_size(1) fn main() {
  var v: i32;
  let p1 = &v;
  let p2 = &v;
  *p1 = 2;
  *p2 = 3;
  pair(&s.a, &s.b);
  element(&x, &x);
  atomics(&w, &w);
}
