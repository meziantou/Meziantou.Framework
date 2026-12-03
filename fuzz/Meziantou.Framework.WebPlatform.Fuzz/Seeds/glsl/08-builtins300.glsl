#version 300 es
layout(location = 3) in vec4 a; in vec4 b; flat out ivec2 vi; void main() { vi = ivec2(gl_VertexID, gl_InstanceID); gl_Position = a + b; }
---
#version 300 es
precision highp float; uniform highp sampler2D s; uniform highp isampler3D t; flat in ivec2 vi; layout(location = 1) out vec4 c; layout(location = 0) out ivec4 d;
void main() {
    float ip; float fp = modf(1.5, ip);
    c = vec4(ip, fp, vec2(textureSize(s, 1))) + texture(s, vec2(0.5)) + textureLod(s, vec2(0.5), 1.0) + textureProj(s, vec3(1.0)) + vec4(texelFetch(t, ivec3(0), 0));
    c += vec4(inverse(mat2(1, 3, 2, 4))) + vec4(determinant(mat3(2.0)), transpose(mat2x3(1, 2, 3, 4, 5, 6))[0].x, outerProduct(vec2(1, 2), vec3(3, 4, 5))[0].x, float[3](1.0, 2.0, 3.0).length());
    c += vec4(unpackHalf2x16(packHalf2x16(vec2(0.5))), intBitsToFloat(floatBitsToInt(1.0)), float(isnan(0.0 / 0.0)));
    d = ivec4(7 / 2, 7 % 3, (3 << 1) | 1, int(17u >> 3)) + vi.xyxy + textureOffset(t, vec3(0.5), ivec3(1)).x;
}
