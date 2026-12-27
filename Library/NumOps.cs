namespace Jyuno.Library;

/// <summary>숫자 타입 T의 계산 (netstandard2.1에는 제네릭 수학이 없어서 타입마다 델리게이트를 둠)</summary>
static class NumOps<T>
{
    public static readonly Func<T , T , T> Add;
    public static readonly Func<T , T> Abs;
    public static readonly Func<T , T , T> Max;
    public static readonly Func<T , T , T> Min;
    public static readonly Func<T , int> Sign;
    public static readonly Func<long , T> FromLong;
    public static readonly Func<T , long> ToLong;
    public static readonly Func<T , double> ToDouble = v => System.Convert.ToDouble(v , System.Globalization.CultureInfo.InvariantCulture);

    static JyunoException noSign() => new(JyunoErrorCode.InvalidArgument , "NaN의 부호는 정할수 없습니다.");

    static NumOps()
    {
        object add, abs, max, min, sign, from, to;
        var t = typeof(T);
        if (t == typeof(int))
        {
            add = (Func<int , int , int>)((a , b) => checked(a + b));
            abs = (Func<int , int>)Math.Abs;
            max = (Func<int , int , int>)Math.Max;
            min = (Func<int , int , int>)Math.Min;
            sign = (Func<int , int>)Math.Sign;
            from = (Func<long , int>)(v => unchecked((int)v));
            to = (Func<int , long>)(v => v);
        }
        else if (t == typeof(long))
        {
            add = (Func<long , long , long>)((a , b) => checked(a + b));
            abs = (Func<long , long>)Math.Abs;
            max = (Func<long , long , long>)Math.Max;
            min = (Func<long , long , long>)Math.Min;
            sign = (Func<long , int>)Math.Sign;
            from = (Func<long , long>)(v => v);
            to = (Func<long , long>)(v => v);
        }
        else if (t == typeof(double))
        {
            add = (Func<double , double , double>)((a , b) => a + b);
            abs = (Func<double , double>)Math.Abs;
            max = (Func<double , double , double>)Math.Max;
            min = (Func<double , double , double>)Math.Min;
            sign = (Func<double , int>)(v => double.IsNaN(v) ? throw noSign() : Math.Sign(v));
            from = (Func<long , double>)(v => v);
            to = (Func<double , long>)(v => (long)v);
        }
        else if (t == typeof(float))
        {
            add = (Func<float , float , float>)((a , b) => a + b);
            abs = (Func<float , float>)Math.Abs;
            max = (Func<float , float , float>)Math.Max;
            min = (Func<float , float , float>)Math.Min;
            sign = (Func<float , int>)(v => float.IsNaN(v) ? throw noSign() : Math.Sign(v));
            from = (Func<long , float>)(v => v);
            to = (Func<float , long>)(v => (long)v);
        }
        else if (t == typeof(decimal))
        {
            add = (Func<decimal , decimal , decimal>)((a , b) => a + b);
            abs = (Func<decimal , decimal>)Math.Abs;
            max = (Func<decimal , decimal , decimal>)Math.Max;
            min = (Func<decimal , decimal , decimal>)Math.Min;
            sign = (Func<decimal , int>)Math.Sign;
            from = (Func<long , decimal>)(v => v);
            to = (Func<decimal , long>)(v => (long)v);
        }
        else if (t == typeof(uint))
        {
            add = (Func<uint , uint , uint>)((a , b) => checked(a + b));
            abs = (Func<uint , uint>)(v => v);
            max = (Func<uint , uint , uint>)Math.Max;
            min = (Func<uint , uint , uint>)Math.Min;
            sign = (Func<uint , int>)(v => v == 0 ? 0 : 1);
            from = (Func<long , uint>)(v => unchecked((uint)v));
            to = (Func<uint , long>)(v => v);
        }
        else if (t == typeof(ulong))
        {
            add = (Func<ulong , ulong , ulong>)((a , b) => checked(a + b));
            abs = (Func<ulong , ulong>)(v => v);
            max = (Func<ulong , ulong , ulong>)Math.Max;
            min = (Func<ulong , ulong , ulong>)Math.Min;
            sign = (Func<ulong , int>)(v => v == 0 ? 0 : 1);
            from = (Func<long , ulong>)(v => unchecked((ulong)v));
            to = (Func<ulong , long>)(v => unchecked((long)v));
        }
        else if (t == typeof(short))
        {
            add = (Func<short , short , short>)((a , b) => checked((short)(a + b)));
            abs = (Func<short , short>)Math.Abs;
            max = (Func<short , short , short>)Math.Max;
            min = (Func<short , short , short>)Math.Min;
            sign = (Func<short , int>)Math.Sign;
            from = (Func<long , short>)(v => unchecked((short)v));
            to = (Func<short , long>)(v => v);
        }
        else if (t == typeof(ushort))
        {
            add = (Func<ushort , ushort , ushort>)((a , b) => checked((ushort)(a + b)));
            abs = (Func<ushort , ushort>)(v => v);
            max = (Func<ushort , ushort , ushort>)Math.Max;
            min = (Func<ushort , ushort , ushort>)Math.Min;
            sign = (Func<ushort , int>)(v => v == 0 ? 0 : 1);
            from = (Func<long , ushort>)(v => unchecked((ushort)v));
            to = (Func<ushort , long>)(v => v);
        }
        else if (t == typeof(sbyte))
        {
            add = (Func<sbyte , sbyte , sbyte>)((a , b) => checked((sbyte)(a + b)));
            abs = (Func<sbyte , sbyte>)Math.Abs;
            max = (Func<sbyte , sbyte , sbyte>)Math.Max;
            min = (Func<sbyte , sbyte , sbyte>)Math.Min;
            sign = (Func<sbyte , int>)Math.Sign;
            from = (Func<long , sbyte>)(v => unchecked((sbyte)v));
            to = (Func<sbyte , long>)(v => v);
        }
        else if (t == typeof(byte))
        {
            add = (Func<byte , byte , byte>)((a , b) => checked((byte)(a + b)));
            abs = (Func<byte , byte>)(v => v);
            max = (Func<byte , byte , byte>)Math.Max;
            min = (Func<byte , byte , byte>)Math.Min;
            sign = (Func<byte , int>)(v => v == 0 ? 0 : 1);
            from = (Func<long , byte>)(v => unchecked((byte)v));
            to = (Func<byte , long>)(v => v);
        }
        else if (t == typeof(System.Numerics.BigInteger))
        {
            add = (Func<System.Numerics.BigInteger , System.Numerics.BigInteger , System.Numerics.BigInteger>)((a , b) => a + b);
            abs = (Func<System.Numerics.BigInteger , System.Numerics.BigInteger>)System.Numerics.BigInteger.Abs;
            max = (Func<System.Numerics.BigInteger , System.Numerics.BigInteger , System.Numerics.BigInteger>)System.Numerics.BigInteger.Max;
            min = (Func<System.Numerics.BigInteger , System.Numerics.BigInteger , System.Numerics.BigInteger>)System.Numerics.BigInteger.Min;
            sign = (Func<System.Numerics.BigInteger , int>)(v => v.Sign);
            from = (Func<long , System.Numerics.BigInteger>)(v => v);
            to = (Func<System.Numerics.BigInteger , long>)(v => (long)v);
            ToDouble = (Func<T , double>)(object)(Func<System.Numerics.BigInteger , double>)BigOps.ToDouble;
        }
        else
            throw new JyunoException(JyunoErrorCode.InvalidArgument , $"'{t.Name}'은(는) 숫자 타입이 아닙니다.");
        Add = (Func<T , T , T>)add;
        Abs = (Func<T , T>)abs;
        Max = (Func<T , T , T>)max;
        Min = (Func<T , T , T>)min;
        Sign = (Func<T , int>)sign;
        FromLong = (Func<long , T>)from;
        ToLong = (Func<T , long>)to;
    }
}
