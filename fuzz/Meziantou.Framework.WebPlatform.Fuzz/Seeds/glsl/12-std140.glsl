#version 300 es
struct S { vec3 a; float b; vec2 c[2]; };
layout(std140, row_major) uniform Block { float f; vec3 v; mat3 m; S s; int i[3]; layout(column_major) mat2x3 n; bool b; } inst;
uniform Other { vec4 x; } others[2];
void main() { gl_Position = vec4(inst.f) + others[1].x + inst.m[0].xyzz + vec4(inst.b); }
---
#version 300 es
void main() { }
