#version 300 es
precision highp float;
out vec4 o;
float f(float x) { return x; }
float f(vec2 x) { return x.x + x.y; }
float f(const int[2] x) { return float(x[0] + x[1]); }
int g(int x);
uint g(uint x) { return x + 1u; }
int g(int x) { return x + 1; }
void h(out float x) { x = 1.0; }
void h(out int x) { x = 1; }
int next = 0;
int i() { return next++; }
void main() {
    float a; int b; float v[4];
    h(a); h(b);
    v[i()] = float(i());
    v[i()] += float(i());
    o = vec4(f(a), f(vec2(b)), f(int[2](1, 2)), float(g(1)) + float(g(1u))) + vec4(v[0], v[1], v[2], v[3]);
}
