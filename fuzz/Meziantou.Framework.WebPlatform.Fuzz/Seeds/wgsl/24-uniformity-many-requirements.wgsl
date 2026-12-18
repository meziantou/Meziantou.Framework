@compute @workgroup_size(64)
fn main(@builtin(local_invocation_index) i: u32) {
    workgroupBarrier();
    storageBarrier();
    workgroupBarrier();
    storageBarrier();
    workgroupBarrier();
    storageBarrier();
    workgroupBarrier();
    storageBarrier();
    if i == 0u {
        workgroupBarrier();
    }
}
