#extension GL_EXT_draw_buffers : require
attribute vec4 a; void main() { gl_Position = a; }
---
#extension GL_EXT_draw_buffers : require
#extension GL_OES_standard_derivatives : enable
#extension GL_EXT_frag_depth : enable
#extension GL_EXT_shader_texture_lod : enable
precision mediump float;
uniform sampler2D s;
void f() { discard; }
void main() {
    gl_FragData[0] = vec4(dFdx(1.0), fwidth(gl_FragCoord.x), 0, 1) + texture2DLodEXT(s, gl_PointCoord, 0.0);
    gl_FragData[3] = vec4(2);
    gl_FragDepthEXT = 0.5;
    if (gl_FrontFacing && gl_FragCoord.x > 2.0) f();
}
