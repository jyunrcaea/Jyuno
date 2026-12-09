// classes.uno가 import하는 타입
namespace Geo {
    struct Vec { x, y =>
        double X = x
        double Y = y
        Vec Add { Vec o => return Vec (X + o.X) (Y + o.Y) }
    }
}

interface IArea { double Area }

class Shape { name =>
    this IArea
    Name = name
    double Area { return 0.0 }
    string Describe { return Name + " " + Area }
}
