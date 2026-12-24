using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Jyuno.Execution;
using Jyuno.Semantics;

namespace Jyuno.Jit;

/// <summary>스크립트의 클래스나 구조체에 대응하는, 필드를 타입대로 담는 .NET 클래스</summary>
sealed class ObjectLayout
{
    public ObjectLayout(Type type , FieldInfo[] fields)
    {
        Type = type;
        Fields = fields;
        Constructor = type.GetConstructor(new[] { typeof(ScriptClass) })!;
    }
    /// <summary><see cref="ScriptObject"/>의 자식</summary>
    public readonly Type Type;
    /// <summary>필드의 자리(<see cref="FieldSymbol.Index"/>)마다 .NET 필드 (부모 것 포함)</summary>
    public readonly FieldInfo[] Fields;
    /// <summary>필드를 채우지 않고 만드는 생성자</summary>
    public readonly ConstructorInfo Constructor;
}

/// <summary>
/// JIT: 클래스와 구조체마다 .NET 클래스를 만듦 (Reflection.Emit). 숫자 필드를 상자에 담지 않고, 객체마다 배열을 따로 만들지 않음.
/// 프로그램마다 모듈 하나를 쓰고, 프로그램을 버리면 함께 수집됨
/// </summary>
sealed class ObjectTypes
{
    ModuleBuilder? module;
    int count;

    public static bool Supported =>
#if NETSTANDARD2_1
        RuntimeFeature.IsDynamicCodeSupported;
#else
        RuntimeFeature.IsDynamicCodeCompiled;
#endif

    static readonly MethodInfo getField = typeof(ScriptObject).GetMethod(nameof(ScriptObject.GetField))!;
    static readonly MethodInfo setField = typeof(ScriptObject).GetMethod(nameof(ScriptObject.SetField))!;
    static readonly MethodInfo copyFrom = typeof(ScriptObject).GetMethod(nameof(ScriptObject.CopyFrom))!;
    static readonly MethodInfo empty = typeof(ScriptObject).GetMethod(nameof(ScriptObject.Empty))!;
    static readonly MethodInfo copyOf = typeof(ScriptObject).GetMethod(nameof(ScriptObject.CopyOf))!;
    static readonly MethodInfo copyValue = typeof(ScriptObject).GetMethod(nameof(ScriptObject.CopyValue))!;

    public ObjectLayout Create(TypeSymbol t , ObjectLayout? parent)
    {
        module ??= AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("Jyuno.Objects") , AssemblyBuilderAccess.RunAndCollect).DefineDynamicModule("Jyuno.Objects");
        var baseType = parent?.Type ?? typeof(ScriptObject);
        var tb = module.DefineType($"{t.FullName}#{count++}" , TypeAttributes.Public | TypeAttributes.Class , baseType);
        var all = new FieldInfo[t.Fields.Count];
        parent?.Fields.CopyTo(all , 0);
        var own = t.Fields.Where(f => f.Owner == t).ToList();
        foreach (var f in own)
            all[f.Index] = tb.DefineField(f.Name , Unifier.Resolve(f.Type).Clr , FieldAttributes.Public);

        var ctor = tb.DefineConstructor(MethodAttributes.Public , CallingConventions.Standard , new[] { typeof(ScriptClass) });
        var il = ctor.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call , parent?.Constructor ?? typeof(ScriptObject).GetConstructor(BindingFlags.NonPublic | BindingFlags.Instance , null , new[] { typeof(ScriptClass) } , null)!);
        il.Emit(OpCodes.Ret);

        il = define(tb , empty);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Newobj , ctor);
        il.Emit(OpCodes.Ret);

        if (own.Count > 0)
        {
            il = define(tb , getField);
            foreach (var f in own)
            {
                var next = il.DefineLabel();
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldc_I4 , f.Index);
                il.Emit(OpCodes.Bne_Un , next);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld , all[f.Index]);
                if (all[f.Index].FieldType.IsValueType)
                    il.Emit(OpCodes.Box , all[f.Index].FieldType);
                il.Emit(OpCodes.Ret);
                il.MarkLabel(next);
            }
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call , baseMethod(baseType , getField));
            il.Emit(OpCodes.Ret);

            il = define(tb , setField);
            foreach (var f in own)
            {
                var next = il.DefineLabel();
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldc_I4 , f.Index);
                il.Emit(OpCodes.Bne_Un , next);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Unbox_Any , all[f.Index].FieldType);
                il.Emit(OpCodes.Stfld , all[f.Index]);
                il.Emit(OpCodes.Ret);
                il.MarkLabel(next);
            }
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Call , baseMethod(baseType , setField));
            il.Emit(OpCodes.Ret);
        }
        if (t.IsStruct)
        {
            // 부모 구조체의 필드까지 모두 (구조체 필드는 복사본)
            il = define(tb , copyFrom);
            foreach (var f in t.Fields)
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldfld , all[f.Index]);
                if (Unifier.StructOf(Unifier.Resolve(f.Type)) is not null)
                    il.Emit(OpCodes.Call , copyOf);
                else if (all[f.Index].FieldType == typeof(object))
                    il.Emit(OpCodes.Call , copyValue);
                il.Emit(OpCodes.Stfld , all[f.Index]);
            }
            il.Emit(OpCodes.Ret);
        }
        var type = tb.CreateType()!;
        var fields = new FieldInfo[all.Length];
        parent?.Fields.CopyTo(fields , 0);
        foreach (var f in own)
            fields[f.Index] = type.GetField(f.Name , BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)!;
        return new ObjectLayout(type , fields);
    }

    static MethodInfo baseMethod(Type baseType , MethodInfo m) =>
        baseType == typeof(ScriptObject) ? m : baseType.GetMethod(m.Name , m.GetParameters().Select(p => p.ParameterType).ToArray())!;

    static ILGenerator define(TypeBuilder tb , MethodInfo m)
    {
        var b = tb.DefineMethod(m.Name , MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig , m.ReturnType , m.GetParameters().Select(p => p.ParameterType).ToArray());
        return b.GetILGenerator();
    }
}
