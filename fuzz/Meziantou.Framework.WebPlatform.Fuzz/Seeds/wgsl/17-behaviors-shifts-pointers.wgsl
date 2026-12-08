const a = -((-9223372036854775807 - 1));
const_assert 0 << 64u == 0;
const b = 10;
const_assert b--3 == 13;

var<private> x : array<i32, 4>;

fn store(p : ptr<private, array<i32, 4>>) {
  *p = array<i32, 4>(1, 2, 3, 4);
}

fn count() -> i32 {
  var i = 0;
  loop {
    i++;
    if i > 3 { break; }
  }
  for (;;) {
    if i > 5 { return i; }
    i++;
  }
}

@fragment
fn main(@builtin(position) position : vec4f) -> @location(0) vec4f {
  store(&x);
  if position.x < 0.0 { discard; }
  return vec4f(f32(count() + x[0]));
}
