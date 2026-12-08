fn f(x: i32, e: u32) -> i32 {
  let a = x / 0;
  let b = extractBits(e, 2u, 31u);
  return a + i32(b) + (x << 32u);
}
