// netstandard2.1 빌드에서 없는 컴파일러용 타입을 채움 (net11.0 빌드에서는 실제 타입을 씀)
#if NETSTANDARD2_1
namespace System.Runtime.CompilerServices
{
    // record와 init에 필요
    internal static class IsExternalInit { }

    // required 멤버에 필요
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Field | AttributeTargets.Property , Inherited = false)]
    internal sealed class RequiredMemberAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.All , AllowMultiple = true , Inherited = false)]
    internal sealed class CompilerFeatureRequiredAttribute : Attribute
    {
        public CompilerFeatureRequiredAttribute(string featureName) => FeatureName = featureName;
        public string FeatureName { get; }
        public bool IsOptional { get; init; }
    }
}

namespace System.Diagnostics.CodeAnalysis
{
    [AttributeUsage(AttributeTargets.Constructor , Inherited = false)]
    internal sealed class SetsRequiredMembersAttribute : Attribute { }
}
#endif
