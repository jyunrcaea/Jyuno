//netstandard2.1 빌드에서 없는 .NET API를 채움
//호출하는 코드는 고치지 않도록 C# 14 확장 멤버(extension 블록)로 같은 이름을 만듦 (net11.0 빌드에서는 실제 API를 씀)
//.NET Core 3.0 이상 런타임에서 돌면 리플렉션으로 실제 API를 찾아 씀 (Mono/Unity처럼 없으면 대신 구현한 것을 씀)
using System.Runtime.CompilerServices;
#if NETSTANDARD2_1
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
#endif

namespace Jyuno
{
    internal static partial class Compat
    {
        //MethodImplOptions.AggressiveOptimization (netstandard2.1에는 없지만 .NET Core 3.0 이상 런타임은 이 값을 읽음)
        internal const MethodImplOptions AggressiveOptimization = (MethodImplOptions)512;
    }
}

#if NETSTANDARD2_1
namespace System.Runtime.CompilerServices
{
    //record와 init에 필요
    internal static class IsExternalInit { }
}

namespace System.Collections.Generic
{
    internal sealed class ReferenceEqualityComparer : IEqualityComparer<object?>, System.Collections.IEqualityComparer
    {
        public static ReferenceEqualityComparer Instance { get; } = new();
        ReferenceEqualityComparer() { }
        public new bool Equals(object? x , object? y) => ReferenceEquals(x , y);
        public int GetHashCode(object? obj) => RuntimeHelpers.GetHashCode(obj!);
    }
}

namespace Jyuno
{
    internal static partial class Compat
    {
        //런타임에 있는 정적 메서드를 델리게이트로 (없으면 null)
        static T? find<T>(Type type , string name , params Type[] args) where T : Delegate
        {
            MethodInfo? m = type.GetMethod(name , BindingFlags.Public | BindingFlags.Static , null , args , null);
            return m is null ? null : (T)Delegate.CreateDelegate(typeof(T) , m);
        }

        internal static readonly Func<long>? TickCount64 =
            typeof(Environment).GetProperty("TickCount64")?.GetMethod is MethodInfo g ? (Func<long>)Delegate.CreateDelegate(typeof(Func<long>) , g) : null;
        internal static readonly PropertyInfo? LinkTarget = typeof(FileSystemInfo).GetProperty("LinkTarget");
        internal static readonly Func<double , double>? Log2 = find<Func<double , double>>(typeof(Math) , "Log2" , typeof(double));
        internal static readonly Action<string , string , bool>? MoveOverwrite = find<Action<string , string , bool>>(typeof(File) , "Move" , typeof(string) , typeof(string) , typeof(bool));
        internal static readonly Func<string , string , FileSystemInfo>? CreateDirLink = find<Func<string , string , FileSystemInfo>>(typeof(Directory) , "CreateSymbolicLink" , typeof(string) , typeof(string));

        [ThreadStatic] static Random? shared;
        internal static Random SharedRandom => shared ??= new Random(Guid.NewGuid().GetHashCode());
    }

    internal static class CompatExtensions
    {
        extension(Array)
        {
            public static int MaxLength => 0x7FFFFFC7;
        }

        extension(Random)
        {
            //Random.Shared처럼 스레드마다 따로 씀
            public static Random Shared => Compat.SharedRandom;
        }

        extension(Random random)
        {
            //[min, max) 범위의 균등 분포 (.NET 6의 Random.NextInt64(long, long))
            public long NextInt64(long min , long max)
            {
                if (min > max) throw new ArgumentOutOfRangeException(nameof(min));
                ulong range = (ulong)(max - min);
                if (range <= 1) return min;
                Span<byte> bytes = stackalloc byte[8];
                ulong limit = ulong.MaxValue - (ulong.MaxValue % range + 1) % range;
                while (true)
                {
                    random.NextBytes(bytes);
                    ulong v = BitConverter.ToUInt64(bytes);
                    if (v <= limit) return min + (long)(v % range);
                }
            }
        }

        extension(Environment)
        {
            //.NET Core 3.0 이상은 실제 TickCount64, 아니면 Stopwatch (ms)
            public static long TickCount64 => Compat.TickCount64 is { } f ? f() : Stopwatch.GetTimestamp() / (Stopwatch.Frequency / 1000);
        }

        extension(OperatingSystem)
        {
            public static bool IsWindows() => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
            public static bool IsMacOS() => RuntimeInformation.IsOSPlatform(OSPlatform.OSX);
        }

        extension(Math)
        {
            public static double Tau => 2 * Math.PI;
            public static double Log2(double x)
            {
                if (Compat.Log2 is { } f) return f(x);
                //2의 거듭제곱은 정확하게: x = m * 2^e (1 <= m < 2)
                if (!(x > 0) || double.IsInfinity(x)) return Math.Log(x) / Math.Log(2);
                long bits = BitConverter.DoubleToInt64Bits(x);
                int e = (int)((bits >> 52) & 0x7FF);
                if (e == 0) return Math.Log(x) / Math.Log(2); //비정규수
                double m = BitConverter.Int64BitsToDouble((bits & 0x000FFFFFFFFFFFFFL) | 0x3FF0000000000000L);
                return (e - 1023) + Math.Log(m) / Math.Log(2);
            }
        }

        extension(Path)
        {
            public static string Join(params string?[] parts)
            {
                string result = "";
                foreach (string? part in parts)
                    result = Path.Join(result.AsSpan() , (part ?? "").AsSpan());
                return result;
            }
            public static bool EndsInDirectorySeparator(string? path)
                => !string.IsNullOrEmpty(path) && (path![path.Length - 1] == Path.DirectorySeparatorChar || path[path.Length - 1] == Path.AltDirectorySeparatorChar);
            //루트('/', 'C:\')는 그대로 둠
            public static string TrimEndingDirectorySeparator(string path)
                => Path.EndsInDirectorySeparator(path) && Path.GetPathRoot(path)?.Length != path.Length ? path.Substring(0 , path.Length - 1) : path;
        }

        extension(File)
        {
            public static void Move(string source , string target , bool overwrite)
            {
                if (Compat.MoveOverwrite is { } f) { f(source , target , overwrite); return; }
                //원자적이지 않음 (Mono/Unity)
                if (overwrite && File.Exists(target)) File.Delete(target);
                File.Move(source , target);
            }
        }

        extension(FileSystemInfo info)
        {
            public string? LinkTarget => Compat.LinkTarget?.GetValue(info) as string;
        }

        extension(Directory)
        {
            public static FileSystemInfo CreateSymbolicLink(string path , string target)
                => Compat.CreateDirLink is { } f ? f(path , target) : throw new PlatformNotSupportedException("이 런타임에서는 심볼릭 링크를 만들수 없습니다.");
        }

        //.NET 6의 FirstOrDefault(predicate, defaultValue)
        public static T FirstOrDefault<T>(this IEnumerable<T> source , Func<T , bool> predicate , T defaultValue)
        {
            foreach (T item in source)
                if (predicate(item)) return item;
            return defaultValue;
        }
    }
}
#endif
