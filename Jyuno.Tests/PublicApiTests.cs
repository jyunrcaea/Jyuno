using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

namespace Jyuno.Tests;

/// <summary>
/// 호환을 보장하는 범위 (README의 '호환을 보장하는 범위'): Jyuno와 Jyuno.Library 네임스페이스에서 [Experimental]이 없는 public.
/// PublicApi.txt는 그 목록입니다. 바뀌면 이 테스트가 실패하므로, 2.x에서는 줄이 없어지거나 고쳐지지 않게 하고 더한 것만 다시 적습니다:
/// <c>JYUNO_UPDATE_API=1 dotnet test --filter PublicApiTests</c>
/// </summary>
public class PublicApiTests
{
    static readonly Assembly jyuno = typeof(Runtime).Assembly;

    static bool promised(MemberInfo m) => m.CustomAttributes.All(a => a.AttributeType.Name != nameof(ExperimentalAttribute));

    [Fact]
    public void OnlyTheTwoNamespacesArePromised()
    {
        var others = jyuno.GetExportedTypes().Where(t => t.Namespace is not ("Jyuno" or "Jyuno.Library"))
            .Where(t => promised(t.DeclaringType ?? t)).Select(t => t.FullName);
        Assert.Empty(others);
    }

    [Fact]
    public void ThePromisedSurfaceDoesNotShowTheRest()
    {
        // 보장하는 멤버의 서명에 보장하지 않는 타입이 있으면 그 타입도 보장하는 셈
        var bad = new List<string>();
        foreach (var t in surface())
            foreach (var m in members(t))
                foreach (var u in used(m).SelectMany(flatten).Where(u => u.Assembly == jyuno))
                    if (!u.IsVisible || !promised(u))
                        bad.Add($"{t.Name}.{m.Name}: {u.Name}");
        Assert.Empty(bad);
    }

    [Fact]
    public void ThePromisedSurfaceIsWrittenDown()
    {
        string actual = describe();
        string path = Path.Combine(source() , "PublicApi.txt");
        if (Environment.GetEnvironmentVariable("JYUNO_UPDATE_API") is "1")
            File.WriteAllText(path , actual);
        var expected = File.ReadAllLines(path);
        var now = actual.Split('\n' , StringSplitOptions.RemoveEmptyEntries);
        Assert.True(expected.SequenceEqual(now) , "보장하는 API가 PublicApi.txt와 다릅니다.\n"
            + string.Join("\n" , expected.Except(now).Select(l => "없어짐: " + l).Concat(now.Except(expected).Select(l => "새로 생김: " + l))));
    }

    static string source([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    static IEnumerable<Type> surface() => jyuno.GetExportedTypes()
        .Where(t => promised(t) && t.Namespace is "Jyuno" or "Jyuno.Library").Where(promised)
        .OrderBy(t => t.FullName , StringComparer.Ordinal);

    const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    /// <summary>public이거나 상속해서 쓸수 있는 protected</summary>
    static IEnumerable<MemberInfo> members(Type t)
    {
        bool open(MethodBase? m) => m is not null && (m.IsPublic || !t.IsSealed && (m.IsFamily || m.IsFamilyOrAssembly));
        foreach (var m in t.GetMembers(Declared))
        {
            if (!promised(m) || m.IsDefined(typeof(CompilerGeneratedAttribute)) && m is not PropertyInfo || typeof(Delegate).IsAssignableFrom(t))
                continue;
            bool shown = m switch {
                MethodInfo x => open(x) && !x.IsSpecialName || x.IsPublic && x.Name.StartsWith("op_" , StringComparison.Ordinal),
                ConstructorInfo x => open(x) && !x.IsStatic,
                PropertyInfo x => open(x.GetMethod) || open(x.SetMethod),
                FieldInfo x => x.IsPublic && !x.IsSpecialName,
                EventInfo x => open(x.AddMethod),
                _ => false
            };
            if (shown)
                yield return m;
        }
    }

    static IEnumerable<Type> used(MemberInfo m) => m switch {
        MethodInfo x => x.GetParameters().Select(p => p.ParameterType).Append(x.ReturnType),
        ConstructorInfo x => x.GetParameters().Select(p => p.ParameterType),
        PropertyInfo x => new[] { x.PropertyType },
        FieldInfo x => new[] { x.FieldType },
        _ => Type.EmptyTypes
    };

    static IEnumerable<Type> flatten(Type t) =>
        t.HasElementType ? flatten(t.GetElementType()!) : t.IsGenericType ? t.GetGenericArguments().SelectMany(flatten).Append(t.GetGenericTypeDefinition()) : new[] { t };

    static string describe()
    {
        var b = new StringBuilder();
        foreach (var t in surface())
        {
            string kind = t.IsEnum ? "enum" : t.IsInterface ? "interface" : typeof(Delegate).IsAssignableFrom(t) ? "delegate" : t.IsValueType ? "struct"
                : t.IsAbstract && t.IsSealed ? "static class" : t.IsAbstract ? "abstract class" : t.IsSealed ? "sealed class" : "class";
            string bases = string.Join(", " , (t.BaseType is Type p && p != typeof(object) && !t.IsValueType ? new[] { p } : Type.EmptyTypes)
                .Concat(t.IsEnum ? Type.EmptyTypes : t.GetInterfaces().Where(i => i.IsVisible).OrderBy(i => i.Name , StringComparer.Ordinal)).Select(name));
            b.Append(kind).Append(' ').Append(t.Namespace).Append('.').Append(name(t)).Append(bases.Length > 0 ? " : " + bases : "").Append('\n');
            foreach (string line in members(t).Select(m => describe(t , m)).OrderBy(l => l , StringComparer.Ordinal))
                b.Append("  ").Append(line).Append('\n');
        }
        return b.ToString();
    }

    static string describe(Type t , MemberInfo m) => m switch {
        FieldInfo { IsLiteral: true } f when t.IsEnum => $"{f.Name} = {Convert.ToInt64(f.GetRawConstantValue())}",
        FieldInfo f => $"{(f.IsLiteral ? "const " : f.IsStatic ? "static " : "")}{name(f.FieldType)} {f.Name}",
        PropertyInfo p => $"{(((p.GetMethod ?? p.SetMethod)!).IsStatic ? "static " : "")}{name(p.PropertyType)} {p.Name}{(p.GetIndexParameters() is { Length: > 0 } ix ? $"[{parameters(ix)}]" : "")}"
            + $" {{{(p.GetMethod?.IsPublic == true ? " get;" : "")}{(p.SetMethod?.IsPublic == true ? p.SetMethod.ReturnParameter.GetRequiredCustomModifiers().Length > 0 ? " init;" : " set;" : "")} }}",
        ConstructorInfo c => $"new({parameters(c.GetParameters())})",
        MethodInfo x => $"{(x.IsStatic ? "static " : x.IsAbstract ? "abstract " : x.IsVirtual && !x.IsFinal ? "virtual " : "")}{name(x.ReturnType)} {x.Name}"
            + $"{(x.IsGenericMethod ? $"<{string.Join(", " , x.GetGenericArguments().Select(name))}>" : "")}({parameters(x.GetParameters())})",
        _ => m.ToString()!
    };

    static string parameters(ParameterInfo[] ps) => string.Join(", " , ps.Select(p => (p.IsDefined(typeof(ParamArrayAttribute)) ? "params " : p.IsOut ? "out " : p.ParameterType.IsByRef ? "ref " : "")
        + name(p.ParameterType) + " " + p.Name + (p.HasDefaultValue ? " = " + (p.DefaultValue is string s ? $"\"{s}\"" : p.DefaultValue is null && p.ParameterType.IsValueType ? "default" : p.DefaultValue ?? "null") : "")));

    static string name(Type t)
    {
        if (t.HasElementType)
            return name(t.GetElementType()!) + (t.IsArray ? "[]" : "");
        if (Nullable.GetUnderlyingType(t) is Type inner)
            return name(inner) + "?";
        if (!t.IsGenericType)
            return t.Name;
        return t.Name.Split('`')[0] + "<" + string.Join(", " , t.GetGenericArguments().Select(name)) + ">";
    }
}
