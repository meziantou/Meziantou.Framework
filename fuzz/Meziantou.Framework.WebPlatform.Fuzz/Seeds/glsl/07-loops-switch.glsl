#version 300 es
void main() { gl_Position = vec4(0); }
---
#version 300 es
precision highp float;
out vec4 o;
float f(inout float x, out int y) { x += 1.0; y = 3; return x * 2.0; }
void main() {
    int sum = 0;
    for (int i = 0; i < 10; i++) { if (i == 2) continue; if (i == 6) break; sum += i; }
    int k = 0;
    do { k++; } while (k < 5);
    int s = 0;
    switch (k) { case 4: s = 4; break; case 5: s = 5; case 6: s += 10; break; default: s = -1; }
    float x = 1.0; int y = 0;
    float r = f(x, y);
    float a[3] = float[3](1.0, 2.0, 3.0);
    int idx = 7;
    o = vec4(float(sum), float(s), r + x + float(y), a[idx] + a[-idx]);
}
