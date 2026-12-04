using Jyuno.Execution;
using Jyuno.Semantics;

namespace Jyuno.Jit;

sealed partial class JitCompiler : Backend
{
    readonly ScriptProgram program;
    readonly ExecContext ctx;
    public JitCompiler(ScriptProgram program , ExecContext ctx)
    {
        this.program = program;
        this.ctx = ctx;
    }
    public override object? RunUnit(UnitInfo unit) => throw new NotImplementedException();
    public override Delegate GetDelegate(FunctionInstance instance) => throw new NotImplementedException();
}
