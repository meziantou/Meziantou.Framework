#version 300 es
#define SUM3(a, b, c) ((a) + (b) + (c))
#define PICK(a, b, c, d) d
void main() { float v[] = float[](1.0, 2.0, SUM3(1.0, 2.0, 3.0)); gl_Position = vec4(v[PICK(0, 1, 2, 1)], float[](0.5, 0.25)[1], 0.0, 1.0); }
