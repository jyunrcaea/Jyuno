// Json.Deserialize의 컬렉션과 클래스 (만든 코드가 타입을 알고 컬렉션을 만듦)
using Jyuno
class Pet { name, age =>
    string Name = name
    long Age = age
    List<string> Tags = []
}
List<long> nums = Json.Deserialize "[1, 2, 3]"
Console.WriteLine nums
int[] arr = Json.Deserialize "[5, 6]"
Console.WriteLine arr
HashSet<string> set = Json.Deserialize "[\"a\", \"b\", \"a\"]"
Console.WriteLine set.Count
Dictionary<string, List<double>> dd = Json.Deserialize "{\"x\": [1, 2.5], \"y\": []}"
Console.WriteLine dd
Pet p = Pet "Mimi" 3
p.Tags.Add "cute"
Pet q = Json.Deserialize (Json.Stringify p)
Console.WriteLine (Json.Stringify q)
