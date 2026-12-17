using System.Buffers.Binary;
using Meziantou.Framework.WebPlatform.Wgsl;

namespace Meziantou.Framework.WebPlatform.WebGpu;

internal sealed partial class SoftwareGpuDevice
{
    /// <summary>The program of a pipeline stage, compiled by its first use.</summary>
    private static ShaderProgram GetProgram(ref object? cache, WgslFunctionDeclaration entryPoint, WgslOverrideValues? overrides)
    {
        if (cache is ShaderProgram program)
            return program;

        program = ShaderCompiler.Compile(entryPoint, overrides ?? WgslOverrideValues.Empty);
        cache = program;
        return program;
    }

    /// <summary>
    /// Creates the memory roots of a program: the memory of the lanes, the workgroup memory, the immediate data, then the
    /// buffers of the bind groups (with their dynamic offsets).
    /// </summary>
    public static ShaderRoot[] CreateRoots(ShaderProgram program, int lanes, GpuBoundGroup?[] bindGroups, byte[] immediates)
    {
        var roots = new ShaderRoot[ShaderProgram.FirstBindingRoot + program.Bindings.Count(static binding => binding.Root >= 0)];
        roots[ShaderProgram.LaneRoot] = new ShaderRoot(new byte[Math.Max(1, program.LaneMemorySize * lanes)], 0, program.LaneMemorySize, program.LaneMemorySize);
        roots[ShaderProgram.WorkgroupRoot] = new ShaderRoot(new byte[program.WorkgroupMemorySize], 0, program.WorkgroupMemorySize);
        roots[ShaderProgram.ImmediateRoot] = new ShaderRoot(immediates, 0, immediates.Length) { IsWritable = false };
        foreach (var binding in program.Bindings)
        {
            if (binding.Root < 0)
                continue;

            var variable = binding.Variable;
            var bound = bindGroups[variable.Group]!;
            var resource = (GpuBufferResource)bound.Group.Resources[(uint)variable.Binding];
            var offset = resource.Offset;
            var dynamicIndex = Array.FindIndex(bound.Group.Layout.DynamicEntries, entry => entry.Binding == (uint)variable.Binding);
            if (dynamicIndex >= 0)
            {
                offset += bound.DynamicOffsets[dynamicIndex];
            }

            var storage = GetStorage(resource.Buffer);
            var size = Math.Min(resource.Size, storage.Size - Math.Min(storage.Size, offset));
            roots[binding.Root] = new ShaderRoot(storage.Bytes, (int)offset, (int)size)
            {
                IsWritable = variable.AddressSpace == WgslAddressSpace.Storage && variable.AccessMode != WgslAccessMode.Read,
            };
        }

        return roots;
    }

    /// <summary>The textures and the samplers of a program, indexed as its bindings.</summary>
    public static ShaderResource?[] CreateResources(ShaderProgram program, GpuBoundGroup?[] bindGroups)
    {
        var resources = new ShaderResource?[program.Bindings.Count];
        for (var i = 0; i < resources.Length; i++)
        {
            var binding = program.Bindings[i];
            if (binding.Root >= 0)
                continue;

            var variable = binding.Variable;
            resources[i] = bindGroups[variable.Group]!.Group.Resources[(uint)variable.Binding] switch
            {
                GpuTextureResource texture => new ShaderTexture(texture.View),
                GpuSamplerResource sampler => new ShaderSampler(sampler.Sampler.Descriptor),
                GpuExternalTextureResource { View: { } view } => new ShaderTexture(view),
                GpuExternalTextureResource { ExternalTexture.Frame: { } frame } => new ShaderTexture(frame),
                _ => null,
            };
        }

        return resources;
    }

    private void ExecuteDispatch(GpuDispatchCommand dispatch, ShaderBudget budget)
    {
        var pipeline = dispatch.Pipeline;
        var cache = pipeline.Program;
        var program = GetProgram(ref cache, pipeline.EntryPoint!, pipeline.Overrides);
        pipeline.Program = cache;

        var (countX, countY, countZ) = (dispatch.X, dispatch.Y, dispatch.Z);
        if (dispatch.IndirectBuffer is { } indirectBuffer)
        {
            Span<byte> arguments = stackalloc byte[12];
            GetStorage(indirectBuffer).Read(dispatch.IndirectOffset, arguments);
            countX = BinaryPrimitives.ReadUInt32LittleEndian(arguments);
            countY = BinaryPrimitives.ReadUInt32LittleEndian(arguments[4..]);
            countZ = BinaryPrimitives.ReadUInt32LittleEndian(arguments[8..]);

            // An indirect dispatch whose size exceeds the limit does nothing (https://gpuweb.github.io/gpuweb/#dom-gpucomputepassencoder-dispatchworkgroupsindirect)
            var max = pipeline.Device.Limit(GpuLimit.MaxComputeWorkgroupsPerDimension);
            if (countX > max || countY > max || countZ > max || pipeline.LinearIndicesOverflow(countX, countY, countZ))
                return;
        }

        if (countX == 0 || countY == 0 || countZ == 0)
            return;

        var (sizeX, sizeY, sizeZ) = pipeline.WorkgroupSize;
        var lanes = (int)(sizeX * sizeY * sizeZ);
        var workgroups = (long)countX * countY * countZ;
        var sharedRoots = CreateRoots(program, lanes, dispatch.BindGroups, dispatch.Immediates);
        var resources = CreateResources(program, dispatch.BindGroups);

        ShaderExecution CreateExecution()
        {
            var roots = (ShaderRoot[])sharedRoots.Clone();
            roots[ShaderProgram.LaneRoot] = new ShaderRoot(new byte[Math.Max(1, program.LaneMemorySize * lanes)], 0, program.LaneMemorySize, program.LaneMemorySize);
            roots[ShaderProgram.WorkgroupRoot] = new ShaderRoot(new byte[program.WorkgroupMemorySize], 0, program.WorkgroupMemorySize);
            var execution = program.CreateExecution(lanes, roots, budget);
            execution.Resources = resources;
            if (pipeline.SubgroupSize != 0)
            {
                execution.SubgroupSize = (int)pipeline.SubgroupSize;
            }

            // The built-in values that do not depend on the workgroup
            foreach (var input in program.Inputs)
            {
                var register = execution.Registers[input.Register];
                for (var lane = 0; lane < lanes; lane++)
                {
                    var x = (uint)lane % sizeX;
                    var y = (uint)lane / sizeX % sizeY;
                    var z = (uint)lane / (sizeX * sizeY);
                    switch (input.Variable.Builtin)
                    {
                        case "local_invocation_id":
                            SetVector(register, input.ComponentOffset, lanes, lane, x, y, z);
                            break;
                        case "local_invocation_index":
                            register[(input.ComponentOffset * lanes) + lane] = (uint)lane;
                            break;
                        case "num_workgroups":
                            SetVector(register, input.ComponentOffset, lanes, lane, countX, countY, countZ);
                            break;
                        case "subgroup_invocation_id":
                            register[(input.ComponentOffset * lanes) + lane] = (uint)(lane % execution.SubgroupSize);
                            break;
                        case "subgroup_size":
                            register[(input.ComponentOffset * lanes) + lane] = (uint)execution.SubgroupSize;
                            break;
                        case "subgroup_id":
                            register[(input.ComponentOffset * lanes) + lane] = (uint)(lane / execution.SubgroupSize);
                            break;
                        case "num_subgroups":
                            register[(input.ComponentOffset * lanes) + lane] = (uint)((lanes + execution.SubgroupSize - 1) / execution.SubgroupSize);
                            break;
                    }
                }
            }

            return execution;
        }

        void RunWorkgroup(ShaderExecution execution, long index)
        {
            var groupX = (uint)(index % countX);
            var groupY = (uint)(index / countX % countY);
            var groupZ = (uint)(index / ((long)countX * countY));
            foreach (var input in program.Inputs)
            {
                var register = execution.Registers[input.Register];
                for (var lane = 0; lane < lanes; lane++)
                {
                    switch (input.Variable.Builtin)
                    {
                        case "workgroup_id":
                            SetVector(register, input.ComponentOffset, lanes, lane, groupX, groupY, groupZ);
                            break;
                        case "global_invocation_id":
                            SetVector(register, input.ComponentOffset, lanes, lane, (groupX * sizeX) + ((uint)lane % sizeX), (groupY * sizeY) + ((uint)lane / sizeX % sizeY), (groupZ * sizeZ) + ((uint)lane / (sizeX * sizeY)));
                            break;
                        case "workgroup_index":
                            register[(input.ComponentOffset * lanes) + lane] = (uint)index;
                            break;
                        case "global_invocation_index":
                            var globalX = (groupX * sizeX) + ((uint)lane % sizeX);
                            var globalY = (groupY * sizeY) + ((uint)lane / sizeX % sizeY);
                            var globalZ = (groupZ * sizeZ) + ((uint)lane / (sizeX * sizeY));
                            register[(input.ComponentOffset * lanes) + lane] = globalX + (globalY * sizeX * countX) + (globalZ * sizeX * countX * sizeY * countY);
                            break;
                    }
                }
            }

            // Each invocation counts as a statement, so that the workgroups of a shader that runs few statements are bounded by
            // the budget too
            execution.Charge(lanes);

            // The workgroup variables are zero-initialized for each workgroup
            Array.Clear(execution.Roots[ShaderProgram.WorkgroupRoot].Data);
            program.Run(execution, ShaderMask.Create(lanes));
        }

        var parallelism = Options.MaxDegreeOfParallelism;
        if (workgroups == 1 || parallelism == 1)
        {
            var execution = CreateExecution();
            for (long index = 0; index < workgroups; index++)
            {
                RunWorkgroup(execution, index);
            }

            program.ReleaseExecution(execution);
            return;
        }

        try
        {
            Parallel.For(0, workgroups, new ParallelOptions { MaxDegreeOfParallelism = parallelism }, CreateExecution, (index, _, execution) =>
            {
                RunWorkgroup(execution, index);
                return execution;
            }, program.ReleaseExecution);
        }
        catch (AggregateException ex) when (ex.InnerExceptions.OfType<GpuBackendDeviceLostException>().FirstOrDefault() is { } lost)
        {
            throw new GpuBackendDeviceLostException(lost.Message);
        }
        catch (AggregateException ex) when (ex.InnerExceptions.OfType<InsufficientExecutionStackException>().Any())
        {
            throw new GpuBackendDeviceLostException("The shaders are too complex for the remaining stack.");
        }
    }

    private static void SetVector(uint[] register, int componentOffset, int lanes, int lane, uint x, uint y, uint z)
    {
        register[(componentOffset * lanes) + lane] = x;
        register[((componentOffset + 1) * lanes) + lane] = y;
        register[((componentOffset + 2) * lanes) + lane] = z;
    }

    private void ExecuteRenderCommands(GpuRenderPassCommand pass, ShaderBudget budget) => new SoftwareRenderer(pass, budget).Run();
}
