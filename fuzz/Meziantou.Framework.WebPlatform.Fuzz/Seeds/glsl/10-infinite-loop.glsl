#version 300 es
void main() { gl_Position = vec4(1); while (true) { } }
---
#version 300 es
precision mediump float; out vec4 o; void main() { for (;;) { o = vec4(1); } }
