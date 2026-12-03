#define SIZE 4
#define ADD(a, b) ((a) + (b))
#if defined(SIZE) && SIZE > 3 && GL_ES
const int n = ADD(SIZE, 1);
#elif 1
#error unreachable
#else
#error unreachable
#endif
#ifdef MISSING
garbage here
#endif
#undef SIZE
#ifndef SIZE
uniform float values[n];
#endif
#pragma optimize(on)
#line 100
void main() { gl_Position = vec4(values[0] + float(__LINE__) + float(__VERSION__)); }
