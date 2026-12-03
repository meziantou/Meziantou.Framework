#version 300 es
layout(std140) uniform Globals { mat4 view; vec4 tint; };
uniform vec4 color;
out vec4 v_color;
void main() { gl_Position = view * vec4(0.0, 0.0, 0.0, 1.0) + tint; v_color = color; }
---
#version 300 es
precision highp float;
in vec4 v_color;
out vec4 o;
void main() { o = v_color; }
