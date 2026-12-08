requires immediate_address_space;

struct Params {
    scale: u32,
    @align(16) offset: vec2u,
}

var<immediate> params: Params;
@group(0) @binding(0) var<storage, read_write> output: array<u32, 2>;

fn read_offset(p: ptr<immediate, Params>, i: u32) -> u32 {
    return (*p).offset[i];
}

@compute @workgroup_size(2)
fn main(@builtin(local_invocation_index) i: u32) {
    output[i] = i * params.scale + read_offset(&params, i);
}
