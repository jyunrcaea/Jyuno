using Jyuno
Console.WriteLine "greet.uno 실행"
counter = 0
void Greet { string who =>
    counter += 1
    Console.WriteLine "hello " + who
}
namespace MyLib {
    const int Version = 3
    auto Twice { x => return x * 2 }
}
