#version 300 es
precision highp float;
#define D(x) x + x + x + x
const float a = D(D(D(1.0)));
const mat4 m = mat4(a) * mat4(2.0) * mat4(3.0);
const vec4 v[3] = vec4[3](m[0], m[1], m[2] + m[3]);
out vec4 o;
void main() { o = D(D(v[1])) + vec4(sin(a), cos(a), float(v.length()), pow(a, 2.0)); }
