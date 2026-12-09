using Jyuno
using Geo
import "lib/shapes.uno"

// 다른 파일의 클래스를 상속
class Circle { r =>
    base = Shape "circle"
    double R = r
    double Area { return 3.0 * R * R }
}
class Rect { w, h =>
    base = Shape "rect"
    double W = w
    double H = h
    double Area { return W * H }
}

Shape s = Circle 2.0
Console.WriteLine s.Describe
List<IArea> areas = [s, Rect 2.0 3.0, Shape "none"]
total = 0.0
for a in areas { total += a.Area }
Console.WriteLine total
for a in areas {
    r = a -> Rect
    if r != null { Console.WriteLine "rect " + r.W + "x" + r.H }
}

// 구조체 값
v = Vec 1.0 2.0
w = v.Add (Vec 0.5 0.5)
v.X = 10.0
Console.WriteLine v
Console.WriteLine w
Console.WriteLine w == (Geo.Vec 1.5 2.5)

// float 필드와 리스트는 float로 보임
struct F { float A = 1.1f ; float? B = null ; List<float> C = [2.2f] }
Console.WriteLine F

// 연결 리스트와 재귀
class Node { v =>
    int Value = v
    Node? Next = null
    int Sum {
        n = Next
        if n != null { return Value + n.Sum }
        return Value
    }
}
head = Node 1
cur = head
for i in Array.Range 4 {
    nx = Node (i + 2)
    cur.Next = nx
    cur = nx
}
Console.WriteLine head.Sum

// 큐 (클래스 안의 리스트)
class Queue {
    List<string> Items = []
    void Push { string s => Items.Add s }
    string Pop {
        x = Items[0]
        Items.RemoveAt 0
        return x
    }
    int Count { return Items.Count }
}
q = Queue
q.Push "a"
q.Push "b"
Console.WriteLine q.Pop + q.Count
