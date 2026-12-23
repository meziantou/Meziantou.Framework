#version 300 es
precision highp float;
out vec4 o;
float a(float x) { return x * 1.01; }
float b(float x) { return a(x) + a(x + 1.0); }
float c(float x) { return b(x) + b(x + 1.0); }
float d(float x) { return c(x) + c(x + 1.0); }
void main() {
    float r = gl_FragCoord.x;
    for (int i = 0; i < 100; i++) { r = d(r); if (r > 1e10) continue; if (i > 50) break; }
    o = vec4(r);
}
