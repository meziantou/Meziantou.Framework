requires unrestricted_pointer_parameters;

override size: u32 = 4u;
var<workgroup> shared_values: array<u32, size>;

struct Big {
  @size(2147483647) a: f32,
}

fn clear(p: ptr<workgroup, array<u32, size>>) {
  (*p)[0] = 0u;
}

fn read(p: ptr<function, vec4u>) -> u32 {
  return dot((*p).yw, (&(*p)).xz);
}

@diagnostic(off, unknown_rule)
@compute @workgroup_size(4)
fn main(@builtin(local_invocation_index) index: u32) {
  clear(&shared_values);
  var v = vec4u(index);
  var i = 0u;
  loop {
    let step = 1u;
    if i > 3u { continue; }
    continuing {
      i = i + step;
      break if i >= 8u;
    }
  }
  { { { _ = read(&v); } } }
}
