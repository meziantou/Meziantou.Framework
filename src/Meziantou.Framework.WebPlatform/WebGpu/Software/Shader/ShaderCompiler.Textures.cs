using Meziantou.Framework.WebPlatform.Wgsl;

namespace Meziantou.Framework.WebPlatform.WebGpu;

internal sealed partial class ShaderCompiler
{
    private ShaderValue CompileTextureOrDerivative(WgslBuiltinCallTarget target, WgslCallExpression call)
    {
        _ = call;
        var type = target.ReturnType ?? WgslScalarType.Bool;
        return AddConstant(type, new uint[type.ComponentCount]);
    }
}
