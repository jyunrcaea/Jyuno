namespace Jyuno;

/// <summary>
/// 오류와 경고의 종류 (<see cref="Diagnostic.Code"/>, <see cref="JyunoException.Code"/>, 스크립트의 <c>e.Code</c>).
/// 메시지의 문장은 버전마다 바뀔수 있으므로 프로그램이 오류를 구분할 때는 이 값을 씁니다.
/// 이름과 숫자는 바뀌지 않고, 나중 버전에서 새 값이 더해질수 있습니다. (모르는 값은 같은 백 단위의 첫 값처럼 다루세요)
/// </summary>
public enum JyunoErrorCode
{
    // ---------- 컴파일: 문법 (100번대) ----------
    /// <summary>문법 오류</summary>
    Syntax = 100,

    // ---------- 컴파일: 이름과 타입 (200번대) ----------
    /// <summary>아래의 어느 것도 아닌 컴파일 오류</summary>
    Compile = 200,
    /// <summary>없는 변수, 함수, 타입, 네임스페이스, 멤버의 이름</summary>
    UndefinedName = 201,
    /// <summary>이미 있는 이름을 다시 선언함</summary>
    DuplicateName = 202,
    /// <summary>같은 이름이 여러 곳에 있어서 어느 것인지 정할수 없음</summary>
    Ambiguous = 203,
    /// <summary>private 멤버를 밖에서 씀</summary>
    Inaccessible = 204,
    /// <summary>인자나 타입 인자의 개수가 다름</summary>
    ArgumentCount = 205,
    /// <summary>값의 타입이 그 자리에 맞지 않음</summary>
    TypeMismatch = 206,
    /// <summary>그 타입에는 쓸수 없는 연산자나 비교</summary>
    InvalidOperator = 207,
    /// <summary>null일수 있는 값을 확인하지 않고 씀</summary>
    NullableValue = 208,
    /// <summary>타입을 정할수 없음 (타입을 적어야 함)</summary>
    CannotInfer = 209,
    /// <summary>값을 넣기 전에 읽는 변수</summary>
    UnassignedVariable = 210,
    /// <summary>값을 반환하지 않는 경로가 있음</summary>
    MissingReturn = 211,
    /// <summary>바꿀수 없는 것 (상수, 읽기 전용 값, 문자열의 글자 등)에 대입함</summary>
    ReadOnly = 212,
    /// <summary>컴파일할 때 정해지는 값만 쓸수 있는 자리</summary>
    NotConstant = 213,
    /// <summary>상수가 타입의 범위를 벗어남</summary>
    ConstantOutOfRange = 214,
    /// <summary>상수를 컴파일할 때 계산하다 난 오류</summary>
    ConstantFailed = 215,
    /// <summary>import할 파일을 읽을수 없거나, 허용되지 않거나, 서로를 import함 (경로에 변수를 쓴 import는 실행 중에 남)</summary>
    ImportFailed = 216,
    /// <summary>AOT나 Native JS로 만들수 없는 기능을 씀</summary>
    NotSupported = 217,

    // ---------- 경고 (300번대) ----------
    /// <summary>경고: null일수 있는 값을 확인하지 않고 null이 될수 없는 타입에 넣음 (<see cref="ConversionMode.Widening"/>)</summary>
    PossibleNull = 301,
    /// <summary>경고: 함수 안에서 새로 만들고 읽지 않은 변수의 이름이 다른 변수와 비슷함</summary>
    MistypedVariable = 302,
    /// <summary>경고: 부르는 곳이 없어서 검사하지 않은 auto 함수나 제네릭 함수가 없는 이름을 씀</summary>
    UncheckedName = 303,

    // ---------- 실행 (400번대) ----------
    /// <summary>아래의 어느 것도 아닌 실행 오류 (호스트가 코드 없이 던진 <see cref="JyunoException"/>도 포함)</summary>
    Runtime = 400,
    /// <summary>throw로 던진 값 (<see cref="JyunoThrownException"/>)</summary>
    Thrown = 401,
    /// <summary>0으로 나눔</summary>
    DivideByZero = 402,
    /// <summary>계산이나 변환의 결과가 타입의 범위를 벗어남</summary>
    Overflow = 403,
    /// <summary>인덱스가 범위를 벗어남</summary>
    IndexOutOfRange = 404,
    /// <summary>null인 값을 씀</summary>
    NullValue = 405,
    /// <summary>값을 그 타입으로 바꿀수 없음</summary>
    InvalidCast = 406,
    /// <summary>문자열(숫자, 날짜, Json, Base64 등)의 형식이 올바르지 않음</summary>
    InvalidFormat = 407,
    /// <summary>함수에 넣을수 없는 인자</summary>
    InvalidArgument = 408,
    /// <summary>지금 상태에서는 할수 없는 일 (반복하는 중에 바꾼 컬렉션, 이미 실행한 스레드 등)</summary>
    InvalidOperation = 409,
    /// <summary>키나 조건에 맞는 원소가 없음</summary>
    NotFound = 410,
    /// <summary>이미 있는 키를 더함</summary>
    DuplicateKey = 411,
    /// <summary>빈 리스트, 배열, 큐, 스택에서 원소를 꺼냄</summary>
    EmptyCollection = 412,
    /// <summary>ttl의 시간이 지남</summary>
    Ttl = 413,

    // ---------- 한도 (500번대): 스크립트가 잡을수 없음 (JyunoLimitException) ----------
    /// <summary>아래의 어느 것도 아닌 한도</summary>
    Limit = 500,
    /// <summary>함수 호출의 깊이 (<see cref="Runtime.CallDepthLimit"/>)</summary>
    CallDepth = 501,
    /// <summary>스택이 모자람 (컴파일하다 모자라면 컴파일 오류의 코드로도 남)</summary>
    Stack = 502,
    /// <summary>메모리 (<see cref="Runtime.MemoryLimit"/>), 또는 컴퓨터의 메모리가 모자람</summary>
    Memory = 503,
    /// <summary>문자열의 길이 (<see cref="Runtime.MaxStringLength"/>)</summary>
    StringLength = 504,
    /// <summary>한번에 만드는 원소의 수</summary>
    ItemCount = 505,
    /// <summary>bigint의 크기</summary>
    BigIntSize = 506,
    /// <summary>스레드의 수 (<see cref="Runtime.MaxThreads"/>)</summary>
    ThreadCount = 507,
    /// <summary>실행 시간 (<see cref="Runtime.TimeLimit"/>)</summary>
    Time = 508,
}

/// <summary>오류와 경고의 심각도</summary>
public enum DiagnosticSeverity
{
    /// <summary>경고: 컴파일은 되고 실행할수 있음</summary>
    Warning,
    /// <summary>컴파일 오류</summary>
    Error
}
