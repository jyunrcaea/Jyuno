using Jyuno
unchecked {
    int i = 2147483647
    i += 1
    Console.WriteLine i
    long l = 9223372036854775807
    l += 1
    Console.WriteLine l
    long m = 3037000499
    Console.WriteLine (m * m)
    Console.WriteLine (m * m * 2)
    long big = 9007199254740993
    Console.WriteLine big
    Console.WriteLine (big - 1)
    Console.WriteLine (big / 2)
    Console.WriteLine (big % 1000)
    Console.WriteLine (-big / 3)
    Console.WriteLine (big << 3)
    Console.WriteLine (big >> 3)
    Console.WriteLine (-big >> 3)
    long one = 1
    Console.WriteLine (one << 63)
    Console.WriteLine (one << 65)
    Console.WriteLine (big & 0xFFFF)
    Console.WriteLine (big | 1)
    Console.WriteLine (big ^ -1)
    Console.WriteLine (~big)
    Console.WriteLine (~one)
    Console.WriteLine (-7 / 2)
    Console.WriteLine (-7 % 3)
    ulong u = 18446744073709551615
    Console.WriteLine u
    Console.WriteLine (u + 2)
    Console.WriteLine (u / 3)
    Console.WriteLine (u >> 1)
    ulong zero = 0
    Console.WriteLine (zero - 1)
    uint w = 4294967295
    Console.WriteLine (w + 1)
    Console.WriteLine (w * w)
    Console.WriteLine (w / 7)
    int k = -5
    Console.WriteLine (k >> 1)
    Console.WriteLine (k << 30)
    Console.WriteLine (k * 1000000000)
    Console.WriteLine (k % 3)
    long nb = -9007199254740993
    Console.WriteLine (nb * 3)
    Console.WriteLine (nb / -1)
    Console.WriteLine (nb == -9007199254740993)
    Console.WriteLine (nb < big)
}
