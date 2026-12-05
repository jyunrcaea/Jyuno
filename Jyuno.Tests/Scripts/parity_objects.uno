using Jyuno
object a = 1
object b = 1
Console.WriteLine (a == b)
object c = 1.0
Console.WriteLine (a == c)
object f = 1.5f
Console.WriteLine f
List<object> os = [1, "a", 2.5, 'c', true]
Console.WriteLine os
Console.WriteLine (os.Contains 1)
Console.WriteLine (os.IndexOf 'c')
Console.WriteLine (os.Contains "a")
long back = (long)a
Console.WriteLine back
object s = "str"
string s2 = (string)s
Console.WriteLine s2
int? n = null
object on = n
Console.WriteLine (on == null)
