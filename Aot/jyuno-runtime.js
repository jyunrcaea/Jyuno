// Jyuno Native JS 런타임: 값, 연산, 오류, 표준 라이브러리.
// 생성기(Jyuno.Aot.JavaScriptGenerator)가 만든 코드 앞에 그대로 붙습니다.
// 결과(출력, 오류 메시지, 줄 번호)가 Interpret, JIT와 같도록 .NET의 동작을 따릅니다.
// long/ulong은 안전한 정수(2^53 미만)면 number, 그보다 크면 BigInt로 둡니다 (값마다 한가지 모양).
const $ = (() => {
    'use strict';
    const MAX = 9007199254740991, MAXB = 9007199254740991n, MINB = -9007199254740991n;
    const I64_MIN = -(2n ** 63n);

    // ---------- 실행 상태 (Native JS에는 스레드가 없으므로 하나) ----------
    // pos: 실행 위치 (파일의 처음 번호 + 줄, 오류가 났을 때만 place로 풀어 봄). limit: 호출 깊이의 한도
    const c = { pos: 0, depth: 0, limit: 1000, checks: 0, files: [], io: null, executed: null, rng: null,
        maxString: 1 << 26, maxCount: 1 << 26, maxBits: 1 << 18, maxJsonDepth: 64, maxMemory: 0, memory: 0 };
    const ttls = [];

    // ---------- 오류 ----------
    // kind: error(잡을수 있음), thrown(throw 값, 잡을수 있음), limit, ttl, host, cancel (잡을수 없음)
    class JyunoFailure extends Error {
        constructor(message, kind, value, deep, code) {
            super(message);
            this.kind = kind || 'error';
            /** 오류의 종류 (.NET의 JyunoErrorCode의 이름) */
            this.code = code || 'Runtime';
            this.value = value;
            /** 호출 깊이나 스택의 한도 (스크립트의 finally도 건너뜀) */
            this.deep = deep === true;
            this.pos = c.pos;
        }
    }
    /** 실행 위치 → { file, line } */
    function place(pos) {
        let found = { file: null, line: pos };
        for (const [file, base] of c.files)
            if (pos >= base) found = { file, line: pos - base };
        return found;
    }
    const err = (message, code) => new JyunoFailure(message, 'error', undefined, false, code);
    const div0 = () => err('0으로 나눌수 없습니다.', 'DivideByZero');
    const overflow = () => err('값이 타입의 범위를 벗어났습니다.', 'Overflow');
    const index = () => err('인덱스가 범위를 벗어났습니다.', 'IndexOutOfRange');
    const nullRef = () => err('null을 처리할수 없습니다.', 'NullValue');
    const format = () => err('문자열의 형식이 올바르지 않습니다.', 'InvalidFormat');
    const empty = () => err('빈 리스트입니다.', 'EmptyCollection');

    /** catch 변수 (.NET의 JyunoError): Message, Value, Line, Code. throw로 던진 값의 메시지는 처음 읽을 때 만듦 (text: 이미 만든 메시지나 null) */
    class ErrorValue {
        constructor(message, value, line, source) {
            this.text = message;
            this.Value = value;
            this.Line = line;
            this.$src = source;
        }
        get Message() { return this.text ??= show(this.Value); }
        get Code() { return this.$src.code; }
        toString() { return this.Message; }
    }

    /** JS의 예외를 Jyuno의 오류로 (잡을수 없는 오류면 null) */
    function failure(e) {
        if (e instanceof JyunoFailure)
            return e;
        if (e instanceof RangeError && /call stack/i.test(e.message))
            return new JyunoFailure('스택이 부족합니다. (함수 호출이나 식이 너무 깊음)', 'limit', undefined, true, 'Stack');
        // JS가 만들수 있는 문자열보다 김 (상한을 그보다 크게 정했을 때)
        if (e instanceof RangeError && /string length/i.test(e.message))
            return new JyunoFailure(`문자열이 너무 깁니다. (최대 ${c.maxString}자)`, 'limit', undefined, false, 'StringLength');
        // 만든 코드가 알린 오류 (JavaScriptGenerator.fail): 까닭은 $why, 0과 -1은 나누는 수
        if (e instanceof ReferenceError && $why !== undefined) {
            const why = $why;
            $why = undefined;
            return why === 'index' ? index() : why === 'deep' ? tooDeepCall() : why === 'null' ? nullRef() : why === 0 ? div0() : overflow();
        }
        if (e instanceof TypeError)
            return Object.assign(nullRef(), { native: e });
        return Object.assign(err(e && e.message ? e.message : String(e)), { native: e });
    }

    /** catch: 잡을수 있는 오류면 catch 변수의 값, 아니면 다시 던짐 */
    function catchValue(e) {
        const f = failure(e);
        if (f.kind !== 'error' && f.kind !== 'thrown')
            throw f;
        return new ErrorValue(f.kind === 'thrown' ? null : f.message, f.kind === 'thrown' ? f.value : f.message, place(f.pos).line, f);
    }

    // 메시지는 잡지 않았을 때 run이 만듦
    const thrown = (value) => new JyunoFailure('', 'thrown', value, false, 'Thrown');
    /** 값 자리의 throw */
    const raise = (value) => { throw thrown(value); };

    // ---------- 함수 호출과 확인 지점 ----------
    // 호출 깊이는 함수의 마지막 인자로 넘김. 라이브러리가 부르는 함수 값은 c.depth에서 받음 (부르기 전에 씀)
    const tooDeepCall = () => new JyunoFailure(`함수 호출이 너무 깊습니다. (최대 ${c.limit})`, 'limit', undefined, true, 'CallDepth');
    /** 함수 값에 들어갈 때 깊이가 한도를 넘었거나 ttl이 있음 */
    function enter(depth) {
        if (depth > c.limit)
            throw tooDeepCall();
        if (c.checks)
            slowTick();
    }
    /** 반복문의 확인 지점 */
    function tick(pos) { c.pos = pos; slowTick(); }
    /** 값을 계산한 다음 실행 위치나 호출 깊이를 다시 씀 */
    const back = (v, pos) => { c.pos = pos; return v; };
    const deep = (v, depth) => { c.depth = depth; return v; };

    const now = typeof performance !== 'undefined' ? () => performance.now() : () => Date.now();

    // 시계는 확인 지점마다 보지 않음: 지난번에 본 뒤로 시간이 거의 지나지 않았으면 (0.05ms) 두배씩 덜 자주 봄
    let quiet = 0, interval = 1, lastLook = 0;
    function slowTick() {
        if (--quiet <= 0) look();
    }
    function look() {
        const t = now(), passed = t - lastLook;
        lastLook = t;
        interval = passed < 0.05 ? Math.min(interval * 2, 4096) : passed > 0.2 ? 1 : interval;
        quiet = interval;
        for (const frame of ttls)
            if (t >= frame.deadline)
                throw new JyunoFailure('ttl의 시간이 지났습니다.', 'ttl', frame, false, 'Ttl');
    }

    function pushTtl(seconds) {
        if (Number.isNaN(seconds) || seconds <= 0)
            return null;
        const frame = { deadline: now() + seconds * 1000 };
        quiet = 0;
        interval = 1;
        ttls.push(frame);
        c.checks = ttls.length > 0 ? 1 : 0;
        return frame;
    }

    function popTtl(frame) {
        const i = ttls.indexOf(frame);
        if (i >= 0)
            ttls.splice(i, 1);
        c.checks = ttls.length > 0 ? 1 : 0;
    }

    const isTtlOf = (e, frame) => e instanceof JyunoFailure && e.kind === 'ttl' && e.value === frame;

    // 동기 대기 (Node.js와 웹 워커는 Atomics.wait, 그 외는 바쁜 대기)
    let sleeper = null;
    function sleep(ms) {
        if (ms <= 0)
            return;
        try {
            sleeper = sleeper || new Int32Array(new SharedArrayBuffer(4));
            Atomics.wait(sleeper, 0, 0, ms);
        }
        catch (_) {
            const end = now() + ms;
            while (now() < end) { }
        }
    }

    function wait(ms) {
        ms = Number(ms);
        if (ms < 0)
            throw err('기다릴 시간은 0 이상이어야 합니다.', 'InvalidArgument');
        if (c.checks)
            look();
        const end = now() + ms;
        while (true) {
            const t = now();
            if (t >= end)
                return;
            let until = end;
            for (const f of ttls)
                until = Math.min(until, f.deadline);
            sleep(Math.max(1, Math.ceil(until - t)));
            if (c.checks)
                look();
        }
    }

    // ---------- 값 보이기 (Values.Show) ----------
    /** object에 담은 값 타입 (숫자, 문자): .NET처럼 타입을 기억함 (같은 타입끼리만 같음, 꺼낼 때 타입 확인) */
    class JBox {
        constructor(v, t) { this.v = v; this.t = t; }
        toString() { return this.t.show(this.v); }
    }

    // .NET의 R 형식: 가장 짧은 숫자, 지수가 precision 이상이거나 -5 이하면 1.5E+17 모양
    function formatReal(x, digits, exp, precision) {
        if (exp >= precision || exp <= -5) {
            const mant = digits.length > 1 ? digits[0] + '.' + digits.slice(1) : digits;
            const e = Math.abs(exp);
            return mant + 'E' + (exp < 0 ? '-' : '+') + (e < 10 ? '0' + e : String(e));
        }
        if (exp < 0)
            return '0.' + '0'.repeat(-exp - 1) + digits;
        if (digits.length <= exp + 1)
            return digits + '0'.repeat(exp + 1 - digits.length);
        return digits.slice(0, exp + 1) + '.' + digits.slice(exp + 1);
    }

    function special(x) {
        if (Number.isNaN(x)) return 'NaN';
        if (x === Infinity) return 'Infinity';
        if (x === -Infinity) return '-Infinity';
        if (x === 0) return Object.is(x, -0) ? '-0' : '0';
        return null;
    }

    function split(text) {
        // "1.2345e+17" → digits "12345", exp 17
        const i = text.indexOf('e');
        return { digits: text.slice(0, i).replace('.', ''), exp: +text.slice(i + 1) };
    }

    function showDouble(x) {
        const s = special(x);
        if (s !== null) return s;
        if (Number.isInteger(x) && Math.abs(x) <= MAX)
            return String(x);
        const { digits, exp } = split(Math.abs(x).toExponential());
        return (x < 0 ? '-' : '') + formatReal(x, digits, exp, 17);
    }

    function showFloat(x) {
        const s = special(x);
        if (s !== null) return s;
        const a = Math.abs(x);
        let p = 1;
        for (; p < 9; p++)
            if (Math.fround(+a.toPrecision(p)) === a)
                break;
        const { digits, exp } = split(a.toExponential(p - 1));
        return (x < 0 ? '-' : '') + formatReal(x, digits.replace(/0+$/, '') || '0', exp, 9);
    }

    function show(v) {
        if (v === null || v === undefined) return 'null';
        switch (typeof v) {
            case 'string': return v;
            case 'boolean': return v ? 'true' : 'false';
            case 'number': return showDouble(v);
            case 'bigint': return v.toString();
            case 'function': return 'function';
        }
        if (v instanceof JBox) return v.t.show(v.v);
        // 다른 값 안에서 보인 메시지는 '[...]'일수 있어서 기억하지 않음
        if (v instanceof ErrorValue) return showing !== null && showing.size > 0 && v.text === null ? show(v.Value) : v.Message;
        if (v instanceof JObj) return v.show();
        if (v instanceof JVal) return showOnce(v, () => v.show());
        if (Array.isArray(v)) {
            return showOnce(v, () => {
                const f = v.$f;
                let s = '[';
                for (let i = 0; i < v.length; i++) {
                    if (i > 0) s += ', ';
                    s = shown(s + (f && v[i] !== null ? showFloat(v[i]) : show(v[i])));
                }
                return shown(s + ']');
            });
        }
        return String(v);
    }
    let shows = 0;
    /**
     * 글로 바꾸는 도중의 확인 (.NET의 ShowWriter와 같음): 지금까지 쓴 길이를 문자열 길이의 상한과 남은 메모리로 막고, 가끔 취소와 ttl을 봄.
     * 메모리는 세지 않고 (결과를 쓰는 곳에서 셈) 들어가는지만 봄
     */
    function shown(s) {
        if ((++shows & 1023) === 0) poll();
        if (s.length > c.maxString || c.maxMemory > 0) {
            const left = c.maxMemory > 0 ? (Math.floor((c.maxMemory - c.memory) / 8) * 8 - 22) / 2 : Infinity;
            if (left < c.maxString && s.length > left) throw memoryFail();
            limitLength(s.length);
        }
        return s;
    }
    /** 자기 자신을 (안에) 다시 담은 컬렉션은 다시 만나면 [...] (.NET의 Values.Show와 같음) */
    function showOnce(v, f) {
        if (showing === null) showing = new Set();
        const seen = showing;
        if (seen.has(v)) return '[...]';
        seen.add(v);
        try { return f(); } finally { seen.delete(v); }
    }

    const concat = (a, b) => concatStrings(show(a), show(b));
    function concatStrings(a, b) {
        if (a === null) a = 'null';
        if (b === null) b = 'null';
        if (a.length + b.length > c.maxString) limitLength(a.length + b.length);
        return a + b;
    }

    /** object끼리의 == (.NET의 Equals: 값 타입은 같은 타입의 같은 값, 문자열은 내용, 그 외는 참조) */
    function objectEquals(a, b) {
        if (a instanceof JObj) return a.equals(b);
        if (a === b) return true;
        if (a instanceof JVal) return a.equals(b);
        if (a instanceof JBox) {
            if (b instanceof JBox) return a.t === b.t && a.t.eq(a.v, b.v);
            return loose(a.v, b);
        }
        if (b instanceof JBox) return loose(b.v, a);
        if (typeof a === 'number' && typeof b === 'number') return a !== a && b !== b;
        return false;
    }
    // 호스트가 준 object 값(타입 없는 숫자)과 비교
    const loose = (x, y) => (typeof y === 'number' || typeof y === 'bigint') && (typeof x === 'number' || typeof x === 'bigint') && x == y;

    /** 라이브러리의 값 (컬렉션, 날짜 등): show()와 equals() (기본은 같은 객체) */
    class JVal {
        show() { return ''; }
        equals(o) { return this === o; }
        toString() { return this.show(); }
    }

    // ---------- 클래스, 구조체, 인터페이스 (.NET의 ScriptClass, ScriptObject) ----------
    /**
     * 타입 정보. kind: 0 클래스, 1 구조체, 2 인터페이스. fields: 필드의 이름, keys: 객체에서의 이름, floats: float 필드 (보일 때),
     * make: 처음 값으로 만드는 함수, copy: 구조체를 복사하는 함수
     */
    class JClass {
        constructor(name, kind, base, fields, keys, floats, interfaces, make, copy) {
            this.name = name;
            this.kind = kind;
            this.base = base;
            this.fields = fields;
            this.keys = keys;
            this.floats = floats;
            this.interfaces = new Set(interfaces);
            this.make = make;
            this.copy = copy;
            this.eq = this.less = this.hash = this.text = null;
        }
        /** 스크립트가 선언한 ==, <, GetHashCode, ToString (없으면 null) */
        own(eq, less, hash, text) { this.eq = eq; this.less = less; this.hash = hash; this.text = text; }
        is(t) {
            if (t.kind === 2) return this.interfaces.has(t);
            for (let c = this; c !== null; c = c.base) if (c === t) return true;
            return false;
        }
        /** 두 타입이 모두 해당하는 가장 가까운 타입의 연산자 (.NET의 ScriptClass.EqualityOf, LessOf) */
        common(o, op) {
            if (this[op] === null || this === o) return this[op];
            for (let c = this; c !== null; c = c.base) if (o.is(c)) return c[op];
            for (const i of this.interfaces) if (i[op] !== null && o.is(i)) return i[op];
            return null;
        }
    }

    let showing = null;
    /** 스크립트의 객체. 타입마다 만든 생성자 함수가 필드를 채움 ($c: 타입 정보, prototype에 있음) */
    class JObj {
        equals(o) {
            if (this.$c.eq !== null && o instanceof JObj) {
                const eq = this.$c.common(o.$c, 'eq');
                if (eq !== null) return eq(this, o);
            }
            if (this.$c.kind !== 1) return this === o;
            if (!(o instanceof JObj) || o.$c !== this.$c) return false;
            for (const k of this.$c.keys)
                if (!fieldEquals(this[k], o[k])) return false;
            return true;
        }
        show() {
            if (showing === null) showing = new Set();
            const seen = showing;
            const cls = this.$c, keys = cls.keys;
            if (seen.has(this)) return cls.name + ' { ... }';
            seen.add(this);
            try {
                if (cls.text !== null) return shown(show(cls.text(this)));
                let s = cls.name + ' {';
                for (let i = 0; i < keys.length; i++) {
                    const v = this[keys[i]];
                    s = shown(s + (i === 0 ? ' ' : ', ') + cls.fields[i] + ' = ' + (cls.floats[i] && typeof v === 'number' ? showFloat(v) : show(v)));
                }
                return shown(s + (keys.length === 0 ? '}' : ' }'));
            } finally {
                seen.delete(this);
            }
        }
        toString() { return this.show(); }
    }
    /** 생성자 함수의 prototype: 부모를 잇고 타입 정보와 메서드 (가상 함수 v번호, 인터페이스 함수 i번호_번호, 인터페이스 표시)를 넣음 */
    function define(create, base, info, methods) {
        create.prototype = Object.create((base || JObj).prototype);
        Object.assign(create.prototype, { constructor: create, $c: info }, methods);
        return info;
    }
    // 구조체의 필드 비교 (ScriptObject.FieldEquals): 실수는 ==, object 필드와 라이브러리의 값 타입(날짜, Tuple 등)은 Equals. 컬렉션은 같은 객체
    function fieldEquals(a, b) {
        if (a === null || a === undefined) return b === null || b === undefined;
        if (a instanceof JObj) return a.$c.kind === 1 || a.$c.eq !== null ? a.equals(b) : a === b;
        if (a instanceof JVal) return a.equals(b);
        if (a instanceof JBox) return objectEquals(a, b);
        return a === b;
    }
    const nn = (o) => { if (o === null || o === undefined) throw nullRef(); return o; };
    /** object 자리의 값을 복사 (구조체면 복사본) */
    const copyValue = (v) => v instanceof JObj && v.$c.kind === 1 ? v.$c.copy(v) : v;

    // ---------- 정수 연산 ----------
    const big = (x) => typeof x === 'bigint' ? x : BigInt(x);
    const lnorm = (b) => b >= MINB && b <= MAXB ? Number(b) : b;
    const unorm = (b) => b <= MAXB ? Number(b) : b;
    const isZero = (x) => x === 0 || x === 0n;
    // 계산한 BigInt를 long, ulong으로 (넘치면 오류)
    const lfit = (b) => { if (b < I64_MIN || b > I64_MAX) throw overflow(); return lnorm(b); };
    const ufit = (b) => { if (b < 0n || b > 0xFFFFFFFFFFFFFFFFn) throw overflow(); return unorm(b); };

    const i32 = {
        div(a, b) { if (b === 0) throw div0(); if (a === -2147483648 && b === -1) throw overflow(); return (a / b) | 0; },
        rem(a, b) { if (b === 0) throw div0(); if (a === -2147483648 && b === -1) throw overflow(); return (a % b) | 0; },
    };
    const u32 = {
        div(a, b) { if (b === 0) throw div0(); return Math.floor(a / b); },
        rem(a, b) { if (b === 0) throw div0(); return a % b; },
    };
    const i64 = {
        add(a, b) {
            if (typeof a === 'number' && typeof b === 'number') { const r = a + b; if (Math.abs(r) <= MAX) return r; }
            return lnorm(BigInt.asIntN(64, big(a) + big(b)));
        },
        sub(a, b) {
            if (typeof a === 'number' && typeof b === 'number') { const r = a - b; if (Math.abs(r) <= MAX) return r; }
            return lnorm(BigInt.asIntN(64, big(a) - big(b)));
        },
        mul(a, b) {
            if (typeof a === 'number' && typeof b === 'number') { const r = a * b; if (Math.abs(r) <= MAX) return r + 0; }
            return lnorm(BigInt.asIntN(64, big(a) * big(b)));
        },
        div(a, b) {
            if (isZero(b)) throw div0();
            if (typeof a === 'number' && typeof b === 'number') return Math.trunc(a / b) + 0;
            const x = big(a), y = big(b);
            if (x === I64_MIN && y === -1n) throw overflow();
            return lnorm(x / y);
        },
        rem(a, b) {
            if (isZero(b)) throw div0();
            if (typeof a === 'number' && typeof b === 'number') return (a % b) + 0;
            const x = big(a), y = big(b);
            if (x === I64_MIN && y === -1n) throw overflow();
            return lnorm(x % y);
        },
        neg(a) { return typeof a === 'number' ? 0 - a : lnorm(BigInt.asIntN(64, -a)); },
        // 넘치면 오류 (위의 것은 unchecked { } 안)
        addc(a, b) {
            if (typeof a === 'number' && typeof b === 'number') { const r = a + b; if (Math.abs(r) <= MAX) return r; }
            return lfit(big(a) + big(b));
        },
        subc(a, b) {
            if (typeof a === 'number' && typeof b === 'number') { const r = a - b; if (Math.abs(r) <= MAX) return r; }
            return lfit(big(a) - big(b));
        },
        mulc(a, b) {
            if (typeof a === 'number' && typeof b === 'number') { const r = a * b; if (Math.abs(r) <= MAX) return r + 0; }
            return lfit(big(a) * big(b));
        },
        negc(a) { return typeof a === 'number' ? 0 - a : lfit(-a); },
        // ~MAX는 -MAX - 1이라서 BigInt
        not(a) { return typeof a === 'number' && a < MAX ? -a - 1 : lnorm(BigInt.asIntN(64, ~big(a))); },
        and(a, b) { return typeof a === 'number' && typeof b === 'number' && (a | 0) === a && (b | 0) === b ? a & b : lnorm(BigInt.asIntN(64, big(a) & big(b))); },
        or(a, b) { return typeof a === 'number' && typeof b === 'number' && (a | 0) === a && (b | 0) === b ? a | b : lnorm(BigInt.asIntN(64, big(a) | big(b))); },
        xor(a, b) { return typeof a === 'number' && typeof b === 'number' && (a | 0) === a && (b | 0) === b ? a ^ b : lnorm(BigInt.asIntN(64, big(a) ^ big(b))); },
        shl(a, s) {
            s &= 63;
            if (typeof a === 'number') { const r = a * 2 ** s; if (r <= MAX && r >= -MAX) return r + 0; }
            return lnorm(BigInt.asIntN(64, big(a) << BigInt(s)));
        },
        shr(a, s) {
            s &= 63;
            if (typeof a === 'number') return Math.floor(a / 2 ** s) + 0;
            return lnorm(BigInt.asIntN(64, a >> BigInt(s)));
        },
    };
    const u64 = {
        add(a, b) {
            if (typeof a === 'number' && typeof b === 'number') { const r = a + b; if (r <= MAX) return r; }
            return unorm(BigInt.asUintN(64, big(a) + big(b)));
        },
        sub(a, b) {
            if (typeof a === 'number' && typeof b === 'number') { const r = a - b; if (r >= 0) return r; }
            return unorm(BigInt.asUintN(64, big(a) - big(b)));
        },
        mul(a, b) {
            if (typeof a === 'number' && typeof b === 'number') { const r = a * b; if (r <= MAX) return r; }
            return unorm(BigInt.asUintN(64, big(a) * big(b)));
        },
        div(a, b) {
            if (isZero(b)) throw div0();
            if (typeof a === 'number' && typeof b === 'number') return Math.floor(a / b);
            return unorm(big(a) / big(b));
        },
        rem(a, b) {
            if (isZero(b)) throw div0();
            if (typeof a === 'number' && typeof b === 'number') return a % b;
            return unorm(big(a) % big(b));
        },
        addc(a, b) {
            if (typeof a === 'number' && typeof b === 'number') { const r = a + b; if (r <= MAX) return r; }
            return ufit(big(a) + big(b));
        },
        subc(a, b) {
            if (typeof a === 'number' && typeof b === 'number') { const r = a - b; if (r >= 0) return r; throw overflow(); }
            return ufit(big(a) - big(b));
        },
        mulc(a, b) {
            if (typeof a === 'number' && typeof b === 'number') { const r = a * b; if (r <= MAX) return r; }
            return ufit(big(a) * big(b));
        },
        not(a) { return unorm(BigInt.asUintN(64, ~big(a))); },
        and(a, b) { return unorm(big(a) & big(b)); },
        or(a, b) { return unorm(big(a) | big(b)); },
        xor(a, b) { return unorm(big(a) ^ big(b)); },
        shl(a, s) { return unorm(BigInt.asUintN(64, big(a) << BigInt(s & 63))); },
        shr(a, s) {
            s &= 63;
            if (typeof a === 'number') return Math.floor(a / 2 ** s);
            return unorm(a >> BigInt(s));
        },
    };

    // ---------- bigint ----------
    const bitLength = (x) => x === 0n ? 0 : (x < 0n ? -x : x).toString(2).length;
    const SMALL = 2147483647n;
    const tooBig = () => limitFail(`bigint가 너무 큽니다. (최대 ${c.maxBits}비트)`, 'BigIntSize');
    const ranges = {
        sbyte: [-128n, 127n], byte: [0n, 255n], short: [-32768n, 32767n], ushort: [0n, 65535n],
        int: [-2147483648n, 2147483647n], uint: [0n, 4294967295n],
        long: [I64_MIN, 9223372036854775807n], ulong: [0n, 18446744073709551615n],
    };
    const bi = {
        mul(a, b) {
            if (a <= SMALL && a >= -SMALL && b <= SMALL && b >= -SMALL) return a * b;
            const bits = bitLength(a) + bitLength(b);
            if (bits - 1 > c.maxBits) throw tooBig();
            const r = a * b;
            if (bits > c.maxBits && bitLength(r) > c.maxBits) throw tooBig();
            return r;
        },
        div(a, b) { if (b === 0n) throw div0(); return a / b; },
        rem(a, b) { if (b === 0n) throw div0(); return a % b; },
        shl(a, n) {
            if (n < 0) return n === -2147483648 ? (a < 0n ? -1n : 0n) : a >> BigInt(-n);
            if (a === 0n || n === 0) return a;
            if (bitLength(a) + n > c.maxBits) throw tooBig();
            return a << BigInt(n);
        },
        shr(a, n) { return n < 0 ? bi.shl(a, n === -2147483648 ? 2147483647 : -n) : a >> BigInt(n); },
        /** bigint → 정수 (범위를 넘으면 오류, .NET의 explicit 변환) */
        to(x, t) {
            const [min, max] = ranges[t.name];
            if (x < min || x > max) throw overflow();
            return t === T.i64 ? lnorm(x) : t === T.u64 ? unorm(x) : Number(x);
        },
        fromReal(x) { if (!Number.isFinite(x)) throw overflow(); return BigInt(Math.trunc(x)); },
    };
    function parseBig(s) {
        const t = trimEnd(trimStart(str(s)));
        if (!/^[+-]?[0-9]+$/.test(t)) return null;
        const digits = t.replace(/^[+-]?0*/, '');
        if ((digits.length - 1) * 3.321928094887362 > c.maxBits + 1) throw tooBig();
        const v = BigInt(t);
        if (bitLength(v) > c.maxBits) throw tooBig();
        return v;
    }
    const BigIntLibrary = {
        Pow_2: (x, e) => {
            if (e < 0) throw err('지수는 0 이상이어야 합니다.', 'InvalidArgument');
            if (e === 0) return 1n;
            const bits = bitLength(x);
            if (bits > 1) {
                if ((bits - 1) * e + 1 > c.maxBits) throw tooBig();
                const r = x ** BigInt(e);
                if (bitLength(r) > c.maxBits) throw tooBig();
                return r;
            }
            return x ** BigInt(e);
        },
        ModPow_3: (x, e, m) => {
            if (e < 0n) throw err('지수는 0 이상이어야 합니다.', 'InvalidArgument');
            if (m === 0n) throw div0();
            let result = 1n % m, base = x % m;
            while (e > 0n) {
                if (e & 1n) result = (result * base) % m;
                base = (base * base) % m;
                e >>= 1n;
                poll();
            }
            return result;
        },
        Gcd_2: (a, b) => {
            a = a < 0n ? -a : a;
            b = b < 0n ? -b : b;
            while (b !== 0n) [a, b] = [b, a % b];
            return a;
        },
        Sqrt_1: (x) => {
            if (x < 0n) throw err('음수의 제곱근은 구할수 없습니다.', 'InvalidArgument');
            if (x < 2n) return x;
            let r = 1n << BigInt(Math.floor((bitLength(x) + 1) / 2));
            while (true) {
                poll();
                const next = (r + x / r) >> 1n;
                if (next >= r) return r;
                r = next;
            }
        },
        BitLength_1: (x) => bitLength(x),
        Parse_1: (s) => { const v = parseBig(s); if (v === null) throw format(); return v; },
        TryParse_1: (s) => parseBig(s),
        ToString_2: (x, radix) => {
            if (radix < 2 || radix > 36) throw err('진법은 2부터 36까지입니다.', 'InvalidArgument');
            const s = x.toString(radix);
            if (s.length > c.maxString) limitLength(s.length);
            return s;
        },
    };

    // ---------- 변환 ----------
    // 실수 → 정수는 .NET 9부터처럼 범위에 맞춤 (NaN은 0)
    function sat(x, min, max) {
        if (x !== x) return 0;
        if (x <= min) return min;
        if (x >= max) return max;
        return Math.trunc(x) + 0;
    }
    const cv = {
        // 정수(number 또는 BigInt) → 32비트 이하
        i32: (x) => typeof x === 'number' ? x | 0 : Number(BigInt.asIntN(32, x)),
        u32: (x) => typeof x === 'number' ? x >>> 0 : Number(BigInt.asUintN(32, x)),
        i16: (x) => (cv.i32(x) << 16) >> 16,
        u16: (x) => cv.i32(x) & 0xFFFF,
        i8: (x) => (cv.i32(x) << 24) >> 24,
        u8: (x) => cv.i32(x) & 0xFF,
        i64: (x) => typeof x === 'number' ? x : lnorm(BigInt.asIntN(64, x)),
        u64: (x) => typeof x === 'number' && x >= 0 ? x : unorm(BigInt.asUintN(64, big(x))),
        char: (x) => String.fromCharCode(cv.i32(x) & 0xFFFF),
        real: (x) => typeof x === 'number' ? x : Number(x),
        // 실수 → 정수
        d2i32: (x) => sat(x, -2147483648, 2147483647),
        d2u32: (x) => sat(x, 0, 4294967295),
        d2i16: (x) => sat(x, -32768, 32767),
        d2u16: (x) => sat(x, 0, 65535),
        d2i8: (x) => sat(x, -128, 127),
        d2u8: (x) => sat(x, 0, 255),
        d2char: (x) => String.fromCharCode(sat(x, 0, 65535)),
        d2i64(x) {
            if (x !== x) return 0;
            if (x >= 9223372036854775807) return 9223372036854775807n;
            if (x <= -9223372036854775808) return I64_MIN;
            const t = Math.trunc(x) + 0;
            return Math.abs(t) <= MAX ? t : BigInt(t);
        },
        d2u64(x) {
            if (x !== x || x <= 0) return 0;
            if (x >= 18446744073709551615) return 18446744073709551615n;
            const t = Math.trunc(x);
            return t <= MAX ? t : BigInt(t);
        },
        code: (s) => s.charCodeAt(0),
    };

    /** 복합 대입의 결과를 작은 정수로: 범위를 넘으면 오류 */
    function fit(x, min, max) {
        if (x < min || x > max) throw overflow();
        return typeof x === 'number' ? x : max > MAX ? (min < 0 ? lnorm(x) : unorm(x)) : Number(x);
    }

    function unwrap(x) {
        if (x === null || x === undefined) throw err('null인 값을 썼습니다.', 'NullValue');
        return x;
    }

    const box = (v, t) => new JBox(v, t);
    const boxn = (v, t) => v === null ? null : new JBox(v, t);
    const plain = (x) => x instanceof JBox ? x.v : x;
    const badCast = () => err('값의 타입을 바꿀수 없습니다.', 'InvalidCast');

    /** object → 값 타입 (타입이 다르면 오류) */
    function unbox(o, t) {
        if (o === null || o === undefined) throw nullRef();
        if (o instanceof JBox) {
            if (o.t !== t) throw badCast();
            return o.v;
        }
        if (typeof o === 'boolean') {
            if (t !== T.bool) throw badCast();
            return o;
        }
        // 호스트가 준 숫자는 타입을 모르므로 그대로
        if ((typeof o === 'number' || typeof o === 'bigint') && t.num) return o;
        throw badCast();
    }
    const unboxn = (o, t) => o === null || o === undefined ? null : unbox(o, t);

    /** object → 참조 타입 (string, 리스트, 함수): 모양이 다르면 오류 */
    function cast(o, kind) {
        if (o === null || o === undefined) return null;
        const ok = kind === 'string' ? typeof o === 'string'
            : kind === 'list' ? Array.isArray(o)
            : kind === 'function' ? typeof o === 'function'
            : kind === 'error' ? o instanceof ErrorValue : true;
        if (!ok) throw badCast();
        return o;
    }

    function toIndex(x) {
        if (typeof x === 'bigint' || x < -2147483648 || x > 2147483647) throw index();
        return x;
    }

    // ---------- 리스트, 배열, 문자열 ----------
    function at(list, i) {
        if (list === null) throw nullRef();
        if (i < 0 || i >= list.length) throw index();
        return list[i];
    }

    function set(list, i, v) {
        if (list === null) throw nullRef();
        if (i < 0 || i >= list.length) throw index();
        list[i] = v;
    }

    function ch(s, i) {
        if (s === null) throw nullRef();
        if (i < 0 || i >= s.length) throw index();
        return s[i];
    }

    const floats = (list) => { Object.defineProperty(list, '$f', { value: 1 }); return list; };

    // ---------- 타입 (제네릭 라이브러리 함수가 받음) ----------
    const numCmp = (a, b) => a < b ? -1 : a > b ? 1 : 0;
    const realCmp = (a, b) => a < b ? -1 : a > b ? 1 : a === b ? 0 : (a !== a ? (b !== b ? 0 : -1) : 1);
    const realEq = (a, b) => a === b || (a !== a && b !== b);
    const notComparable = (a, b) => {
        if (a === b) return 0;
        if (a === null) return -1;
        if (b === null) return 1;
        throw err('크기를 비교할수 없는 값입니다.', 'InvalidArgument');
    };
    /** 스크립트의 객체: 선언한 <로 (Comparers.Compare) */
    const userCmp = (a, b) => {
        if (a === b || a === null || b === null || !(a instanceof JObj && b instanceof JObj)) return notComparable(a, b);
        const less = a.$c.common(b.$c, 'less');
        if (less === null) throw err(`크기를 비교할수 없는 값입니다. ('${a.$c.name}'에 'bool operator<'를 정의하면 비교할수 있습니다)`, 'InvalidArgument');
        return less(a, b) ? -1 : less(b, a) ? 1 : 0;
    };
    const nanSign = () => err('NaN의 부호는 정할수 없습니다.', 'InvalidArgument');
    // 원소 하나의 크기 (메모리 한도, .NET의 Memory.ElementSize와 같음)
    const intBytes = { int: 4, uint: 4, short: 2, ushort: 2, sbyte: 1, byte: 1, long: 8, ulong: 8 };
    function objectCmp(a, b) {
        if (a instanceof JBox && b instanceof JBox && a.t === b.t) return a.t.cmp(a.v, b.v);
        if (typeof a === 'string' && typeof b === 'string') return a < b ? -1 : a > b ? 1 : 0;
        if (typeof a === 'boolean' && typeof b === 'boolean') return a === b ? 0 : a ? 1 : -1;
        if (a instanceof JVal && b instanceof JVal && a.compare && a.constructor === b.constructor) return a.compare(b);
        return userCmp(a, b);
    }
    function intType(name, def, wrap, opts) {
        return Object.assign({
            name, def, bytes: intBytes[name], eq: (a, b) => a === b, cmp: numCmp, show,
            add: (a, b) => { const r = a + b; if (wrap(r) !== r) throw overflow(); return r; }, abs: (a) => a < 0 ? wrap(-a) : a, sign: (a) => a < 0 ? -1 : a > 0 ? 1 : 0,
            max: (a, b) => a >= b ? a : b, min: (a, b) => a <= b ? a : b,
            from: (i) => wrap(Number(i)), num: true,
        }, opts);
    }
    const T = {
        i32: intType('int', 0, (x) => x | 0, { abs: (a) => { if (a === -2147483648) throw overflow(); return a < 0 ? -a : a; } }),
        u32: intType('uint', 0, (x) => x >>> 0, { abs: (a) => a, sign: (a) => a === 0 ? 0 : 1 }),
        i16: intType('short', 0, (x) => (x << 16) >> 16, { abs: (a) => { if (a === -32768) throw overflow(); return a < 0 ? -a : a; } }),
        u16: intType('ushort', 0, (x) => x & 0xFFFF, { abs: (a) => a, sign: (a) => a === 0 ? 0 : 1 }),
        i8: intType('sbyte', 0, (x) => (x << 24) >> 24, { abs: (a) => { if (a === -128) throw overflow(); return a < 0 ? -a : a; } }),
        u8: intType('byte', 0, (x) => x & 0xFF, { abs: (a) => a, sign: (a) => a === 0 ? 0 : 1 }),
        i64: intType('long', 0, (x) => x, {
            add: i64.addc, from: (i) => i,
            abs: (a) => { if (a === I64_MIN) throw overflow(); return a < 0 ? i64.neg(a) : a; },
        }),
        u64: intType('ulong', 0, (x) => x, { add: u64.addc, abs: (a) => a, sign: (a) => isZero(a) ? 0 : 1, from: (i) => cv.u64(i) }),
        f64: {
            name: 'double', def: 0, bytes: 8, eq: realEq, cmp: realCmp, show: showDouble, num: true,
            add: (a, b) => a + b, abs: Math.abs, max: (a, b) => (a !== a || b !== b) ? NaN : Math.max(a, b), min: (a, b) => (a !== a || b !== b) ? NaN : Math.min(a, b),
            sign(a) { if (a !== a) throw nanSign(); return a < 0 ? -1 : a > 0 ? 1 : 0; },
            from: (i) => Number(i),
        },
        f32: {
            name: 'float', def: 0, bytes: 4, eq: realEq, cmp: realCmp, show: showFloat, num: true, float: true,
            add: (a, b) => Math.fround(a + b), abs: Math.abs, max: (a, b) => (a !== a || b !== b) ? NaN : Math.max(a, b), min: (a, b) => (a !== a || b !== b) ? NaN : Math.min(a, b),
            sign(a) { if (a !== a) throw nanSign(); return a < 0 ? -1 : a > 0 ? 1 : 0; },
            from: (i) => Math.fround(Number(i)),
        },
        bool: { name: 'bool', def: false, bytes: 1, eq: (a, b) => a === b, cmp: (a, b) => a === b ? 0 : a ? 1 : -1, show },
        char: { name: 'char', def: '\0', bytes: 2, eq: (a, b) => a === b, cmp: (a, b) => a < b ? -1 : a > b ? 1 : 0, show },
        string: { name: 'string', def: null, eq: (a, b) => a === b, cmp: (a, b) => a === null ? (b === null ? 0 : -1) : b === null ? 1 : a < b ? -1 : a > b ? 1 : 0, show },
        ref: { name: 'object', def: null, eq: (a, b) => a === b, cmp: notComparable, show },
        user: { name: 'object', def: null, eq: (a, b) => a instanceof JObj ? a.equals(b) : a === b, cmp: userCmp, show },
        obj: { name: 'object', def: null, eq: objectEquals, cmp: objectCmp, show },
        // 라이브러리의 값 타입 (KeyValuePair, DateTime 등): 내용으로 비교
        val: {
            name: 'object', def: null, show,
            eq: (a, b) => a === b || (a instanceof JVal && a.equals(b)),
            cmp: (a, b) => a instanceof JVal && a.compare ? a.compare(b) : notComparable(a, b),
        },
        big: {
            name: 'bigint', def: 0n, bytes: 16, eq: (a, b) => a === b, cmp: numCmp, show: (v) => v.toString(), num: true,
            add: (a, b) => a + b, abs: (a) => a < 0n ? -a : a, sign: (a) => a < 0n ? -1 : a > 0n ? 1 : 0,
            max: (a, b) => a >= b ? a : b, min: (a, b) => a <= b ? a : b, from: (i) => BigInt(i),
        },
    };
    // 원소 크기를 바꾼 타입 정보 (튜플 같은 값 타입)
    T.sized = (base, bytes) => Object.assign(Object.create(base), { bytes });
    function nullableBytes(s) { const a = Math.min(s, 8); return Math.floor((s + a + a - 1) / a) * a; }
    // T?: null은 값보다 작음
    T.nullable = (inner) => ({
        name: inner.name + '?', inner, def: null, bytes: nullableBytes(inner.bytes ?? 8), float: inner.float, show: (v) => v === null ? 'null' : inner.show(v),
        eq: (a, b) => a === null || b === null ? a === b : inner.eq(a, b),
        cmp: (a, b) => a === null ? (b === null ? 0 : -1) : b === null ? 1 : inner.cmp(a, b),
    });

    // ---------- 날짜와 시간 (.NET의 TimeOps와 같은 규칙과 메시지) ----------
    const TPMS = 10000n, TPS = 10000000n, TPM = 600000000n, TPH = 36000000000n, TPD = 864000000000n;
    const MAX_DATE = 3155378975999999999n, I64_MAX = 9223372036854775807n;
    const dateRange = () => err('날짜가 범위를 벗어났습니다.', 'Overflow');
    const isLeap = (y) => y % 4 === 0 && (y % 100 !== 0 || y % 400 === 0);
    const monthDays = [31, 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31];
    const daysIn = (y, m) => m === 2 && isLeap(y) ? 29 : monthDays[m - 1];
    const pad = (v, w) => String(v).padStart(w, '0');
    /** 0001-01-01부터 지난 날 → [년, 월, 일] (그레고리력) */
    function civil(days) {
        const z = days + 306;
        const era = Math.floor(z / 146097);
        const doe = z - era * 146097;
        const yoe = Math.floor((doe - Math.floor(doe / 1460) + Math.floor(doe / 36524) - Math.floor(doe / 146096)) / 365);
        const doy = doe - (365 * yoe + Math.floor(yoe / 4) - Math.floor(yoe / 100));
        const mp = Math.floor((5 * doy + 2) / 153);
        const d = doy - Math.floor((153 * mp + 2) / 5) + 1;
        const m = mp < 10 ? mp + 3 : mp - 9;
        const y = yoe + era * 400;
        return [m <= 2 ? y + 1 : y, m, d];
    }
    /** 년 월 일 → 0001-01-01부터 지난 날 */
    function daysFrom(y, m, d) {
        if (m <= 2) y--;
        const era = Math.floor(y / 400);
        const yoe = y - era * 400;
        const doy = Math.floor((153 * (m > 2 ? m - 3 : m + 9) + 2) / 5) + d - 1;
        return era * 146097 + yoe * 365 + Math.floor(yoe / 4) - Math.floor(yoe / 100) + doy - 306;
    }
    /** 날짜 (DateTime): 0001-01-01부터 100나노초 단위 (BigInt) */
    class JDate extends JVal {
        constructor(t) { super(); this.t = t; }
        parts() {
            const days = Number(this.t / TPD), tod = Number(this.t % TPD);
            const [y, m, d] = civil(days);
            return { y, m, d, h: Math.floor(tod / 36000000000), mi: Math.floor(tod / 600000000) % 60, s: Math.floor(tod / 10000000) % 60, f: tod % 10000000, days };
        }
        show() { return showDate(this, ' '); }
        equals(o) { return o instanceof JDate && o.t === this.t; }
        compare(o) { return this.t < o.t ? -1 : this.t > o.t ? 1 : 0; }
        key() { return 'D' + this.t; }
    }
    /** 시간 간격 (TimeSpan): 100나노초 단위 (BigInt) */
    class JSpan extends JVal {
        constructor(t) { super(); this.t = t; }
        show() { return showSpan(this.t); }
        equals(o) { return o instanceof JSpan && o.t === this.t; }
        compare(o) { return this.t < o.t ? -1 : this.t > o.t ? 1 : 0; }
        key() { return 'S' + this.t; }
    }
    T.date = { name: 'DateTime', def: new JDate(0n), eq: (a, b) => a.t === b.t, cmp: (a, b) => a.compare(b), show: (v) => v.show() };
    T.span = { name: 'TimeSpan', def: new JSpan(0n), eq: (a, b) => a.t === b.t, cmp: (a, b) => a.compare(b), show: (v) => v.show() };
    function showDate(d, sep) {
        const p = d.parts();
        const f = p.f === 0 ? '' : '.' + pad(p.f, 7).replace(/0+$/, '');
        return pad(p.y, 4) + '-' + pad(p.m, 2) + '-' + pad(p.d, 2) + sep + pad(p.h, 2) + ':' + pad(p.mi, 2) + ':' + pad(p.s, 2) + f;
    }
    function showSpan(t) {
        let r = '';
        if (t < 0n) { r = '-'; t = -t; }
        const days = t / TPD, rem = Number(t % TPD);
        if (days > 0n) r += days + '.';
        r += pad(Math.floor(rem / 36000000000), 2) + ':' + pad(Math.floor(rem / 600000000) % 60, 2) + ':' + pad(Math.floor(rem / 10000000) % 60, 2);
        const f = rem % 10000000;
        if (f > 0) r += '.' + pad(f, 7);
        return r;
    }
    function addTicks(d, delta) {
        const t = d.t + delta;
        if (t < 0n || t > MAX_DATE) throw dateRange();
        return new JDate(t);
    }
    /** 실수 × 단위 → 틱 (가장 가까운 정수, 0.5는 0에서 먼 쪽). 범위를 넘으면 null */
    function roundTicks(value, unit) {
        const t = value * unit;
        if (t !== t || t >= 9223372036854775807 || t < -9223372036854775808) return null;
        const r = t >= 0 ? Math.floor(t + 0.5) : -Math.floor(-t + 0.5);
        if (r >= 9223372036854775807) return null;
        return BigInt(r);
    }
    function addUnits(d, value, unit) {
        const r = roundTicks(value, unit);
        if (r === null) throw dateRange();
        return addTicks(d, r);
    }
    function spanOf(value, unit) {
        const r = roundTicks(value, unit);
        if (r === null) throw overflow();
        return new JSpan(r);
    }
    const checkSpan = (t) => { if (t > I64_MAX || t < I64_MIN) throw overflow(); return new JSpan(t); };
    function addMonths(d, months) {
        if (months < -120000 || months > 120000) throw dateRange();
        const p = d.parts();
        let m = p.m - 1 + months;
        const y = p.y + Math.floor(m / 12);
        m = ((m % 12) + 12) % 12 + 1;
        if (y < 1 || y > 9999) throw dateRange();
        const day = Math.min(p.d, daysIn(y, m));
        return new JDate(BigInt(daysFrom(y, m, day)) * TPD + d.t % TPD);
    }
    function newDate(y, m, d, h, mi, s, ms) {
        if (y < 1 || y > 9999 || m < 1 || m > 12 || d < 1 || d > daysIn(y, m) || h < 0 || h > 23 || mi < 0 || mi > 59 || s < 0 || s > 59 || ms < 0 || ms > 999)
            throw err('날짜나 시간이 올바르지 않습니다.', 'InvalidArgument');
        return new JDate(BigInt(daysFrom(y, m, d)) * TPD + BigInt(h) * TPH + BigInt(mi) * TPM + BigInt(s) * TPS + BigInt(ms) * TPMS);
    }
    const newSpan = (days, h, mi, s, ms) =>
        checkSpan((((BigInt(days) * 24n + BigInt(h)) * 60n + BigInt(mi)) * 60n + BigInt(s)) * TPS + BigInt(ms) * TPMS);
    const dayNames = ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'];
    const monthNames = ['January', 'February', 'March', 'April', 'May', 'June', 'July', 'August', 'September', 'October', 'November', 'December'];
    /** 사용자 지정 형식 (yyyy, MM, dd, HH, hh, mm, ss, f~fffffff, tt, ddd, MMMM 등) */
    function formatDate(d, format) {
        if (format === null || format === undefined) throw nullRef();
        const p = d.parts(), dow = (p.days + 1) % 7;
        const bad = () => err('날짜 형식 문자열이 올바르지 않습니다.', 'InvalidFormat');
        let r = '', i = 0;
        while (i < format.length) {
            const ch = format[i];
            let run = 1;
            while (i + run < format.length && format[i + run] === ch) run++;
            switch (ch) {
                case 'y': r += run <= 2 ? pad(p.y % 100, run) : pad(p.y, run); break;
                case 'M': r += run <= 2 ? pad(p.m, run) : run === 3 ? monthNames[p.m - 1].slice(0, 3) : monthNames[p.m - 1]; break;
                case 'd': r += run <= 2 ? pad(p.d, run) : run === 3 ? dayNames[dow].slice(0, 3) : dayNames[dow]; break;
                case 'H': r += pad(p.h, Math.min(run, 2)); break;
                case 'h': r += pad(p.h % 12 === 0 ? 12 : p.h % 12, Math.min(run, 2)); break;
                case 'm': r += pad(p.mi, Math.min(run, 2)); break;
                case 's': r += pad(p.s, Math.min(run, 2)); break;
                case 't': { const ampm = p.h < 12 ? 'AM' : 'PM'; r += run === 1 ? ampm[0] : ampm; break; }
                case 'f':
                    if (run > 7) throw bad();
                    r += pad(p.f, 7).slice(0, run);
                    break;
                case "'": case '"': {
                    const end = format.indexOf(ch, i + 1);
                    if (end < 0) throw bad();
                    r += format.slice(i + 1, end);
                    i = end + 1;
                    continue;
                }
                case '\\':
                    if (i + 1 >= format.length) throw bad();
                    r += format[i + 1];
                    i += 2;
                    continue;
                default:
                    r += ch;
                    i++;
                    continue;
            }
            i += run;
        }
        return checkedString(r);
    }
    // 읽기: 숫자 count자리 (아니면 -1), 소수 1~7자리 → 틱 (없으면 -1)
    function readDigits(st, count) {
        const s = st.s;
        if (st.i + count > s.length) return -1;
        let v = 0;
        for (let k = 0; k < count; k++) {
            const x = s.charCodeAt(st.i + k);
            if (x < 48 || x > 57) return -1;
            v = v * 10 + (x - 48);
        }
        st.i += count;
        return v;
    }
    const isDigitAt = (s, k) => k < s.length && s.charCodeAt(k) >= 48 && s.charCodeAt(k) <= 57;
    function readFraction(st) {
        const s = st.s, start = st.i;
        let v = 0;
        while (isDigitAt(s, st.i) && st.i - start < 7) v = v * 10 + (s.charCodeAt(st.i++) - 48);
        const n = st.i - start;
        if (n === 0) return -1;
        for (let k = n; k < 7; k++) v *= 10;
        return v;
    }
    /** 시:분[:초[.소수]] 다음 (st.i는 시의 앞) → 틱, 틀리면 null */
    function readClock(st, hourDigits) {
        const s = st.s;
        const h = readDigits(st, hourDigits);
        if (h < 0 || h > 23 || st.i >= s.length || s[st.i++] !== ':') return null;
        const mi = readDigits(st, 2);
        if (mi < 0 || mi > 59) return null;
        let t = BigInt(h) * TPH + BigInt(mi) * TPM;
        if (st.i < s.length && s[st.i] === ':') {
            st.i++;
            const sec = readDigits(st, 2);
            if (sec < 0 || sec > 59) return null;
            t += BigInt(sec) * TPS;
            if (st.i < s.length && s[st.i] === '.') {
                st.i++;
                const f = readFraction(st);
                if (f < 0) return null;
                t += BigInt(f);
            }
        }
        return t;
    }
    function parseDate(s) {
        if (s === null || s === undefined) throw nullRef();
        const st = { s, i: 0 };
        const y = readDigits(st, 4);
        if (y < 1 || st.i >= s.length || s[st.i++] !== '-') return null;
        const m = readDigits(st, 2);
        if (m < 1 || m > 12 || st.i >= s.length || s[st.i++] !== '-') return null;
        const d = readDigits(st, 2);
        if (d < 1 || d > daysIn(y, m)) return null;
        let t = BigInt(daysFrom(y, m, d)) * TPD;
        if (st.i === s.length) return new JDate(t);
        if (s[st.i] !== 'T' && s[st.i] !== ' ') return null;
        st.i++;
        const clock = readClock(st, 2);
        if (clock === null) return null;
        t += clock;
        if (st.i < s.length && s[st.i] === 'Z') st.i++;
        else if (st.i < s.length && (s[st.i] === '+' || s[st.i] === '-')) {
            const sign = s[st.i++] === '+' ? 1n : -1n;
            const oh = readDigits(st, 2);
            if (oh < 0 || oh > 23 || st.i >= s.length || s[st.i++] !== ':') return null;
            const om = readDigits(st, 2);
            if (om < 0 || om > 59) return null;
            t -= sign * (BigInt(oh) * TPH + BigInt(om) * TPM);
            if (t < 0n || t > MAX_DATE) return null;
        }
        return st.i === s.length ? new JDate(t) : null;
    }
    function parseSpan(s) {
        if (s === null || s === undefined) throw nullRef();
        const st = { s, i: 0 };
        const negative = s.length > 0 && s[0] === '-';
        if (negative) st.i++;
        let start = st.i;
        while (isDigitAt(s, st.i)) st.i++;
        let days = 0n;
        if (st.i < s.length && s[st.i] === '.') {
            if (st.i === start || st.i - start > 8) return null;
            days = BigInt(s.slice(start, st.i));
            start = ++st.i;
            while (isDigitAt(s, st.i)) st.i++;
        }
        const n = st.i - start;
        if (n < 1 || n > 2) return null;
        st.i = start;
        const clock = readClock(st, n);
        if (clock === null || st.i !== s.length) return null;
        let t = days * TPD + clock;
        if (negative) t = -t;
        return t > I64_MAX || t < I64_MIN ? null : new JSpan(t);
    }
    const localTicks = (d) => BigInt(daysFrom(d.getFullYear(), d.getMonth() + 1, d.getDate())) * TPD
        + BigInt(((d.getHours() * 60 + d.getMinutes()) * 60 + d.getSeconds()) * 1000 + d.getMilliseconds()) * TPMS;
    const dateCmp = (a, b) => a.t < b.t ? -1 : a.t > b.t ? 1 : 0;
    const DateTimeLibrary = {
        New_3: (y, m, d) => newDate(y, m, d, 0, 0, 0, 0),
        New_6: (y, m, d, h, mi, s) => newDate(y, m, d, h, mi, s, 0),
        New_7: (y, m, d, h, mi, s, ms) => newDate(y, m, d, h, mi, s, ms),
        FromTicks_1: (t) => { const b = BigInt(t); if (b < 0n || b > MAX_DATE) throw dateRange(); return new JDate(b); },
        Parse_1: (s) => { const r = parseDate(s); if (r === null) throw err('날짜 형식이 올바르지 않습니다.', 'InvalidFormat'); return r; },
        TryParse_1: (s) => parseDate(s),
        IsLeapYear_1: (y) => { if (y < 1 || y > 9999) throw dateRange(); return isLeap(y); },
        DaysInMonth_2: (y, m) => { if (y < 1 || y > 9999 || m < 1 || m > 12) throw dateRange(); return daysIn(y, m); },
        Year_1: (d) => d.parts().y,
        Month_1: (d) => d.parts().m,
        Day_1: (d) => d.parts().d,
        Hour_1: (d) => d.parts().h,
        Minute_1: (d) => d.parts().mi,
        Second_1: (d) => d.parts().s,
        Millisecond_1: (d) => Math.floor(d.parts().f / 10000),
        DayOfWeek_1: (d) => (d.parts().days + 1) % 7,
        DayOfYear_1: (d) => { const p = d.parts(); return p.days - daysFrom(p.y, 1, 1) + 1; },
        Ticks_1: (d) => lnorm(d.t),
        Date_1: (d) => new JDate(d.t - d.t % TPD),
        TimeOfDay_1: (d) => new JSpan(d.t % TPD),
        AddYears_2: (d, n) => { if (n < -10000 || n > 10000) throw dateRange(); return addMonths(d, n * 12); },
        AddMonths_2: (d, n) => addMonths(d, n),
        AddDays_2: (d, v) => addUnits(d, v, 864000000000),
        AddHours_2: (d, v) => addUnits(d, v, 36000000000),
        AddMinutes_2: (d, v) => addUnits(d, v, 600000000),
        AddSeconds_2: (d, v) => addUnits(d, v, 10000000),
        AddMilliseconds_2: (d, v) => addUnits(d, v, 10000),
        Add_2: (d, s) => addTicks(d, s.t),
        Subtract_2: (a, b) => new JSpan(a.t - b.t),
        Compare_2: dateCmp,
        ToString_2: (d, f) => formatDate(d, f),
        Plus_2: (d, s) => addTicks(d, s.t),
        Minus_2: (d, s) => { if (s.t === I64_MIN) throw dateRange(); return addTicks(d, -s.t); },
        Eq_2: (a, b) => a.t === b.t,
        Lt_2: (a, b) => a.t < b.t,
        Le_2: (a, b) => a.t <= b.t,
        Gt_2: (a, b) => a.t > b.t,
        Ge_2: (a, b) => a.t >= b.t,
    };
    const TimeSpanLibrary = {
        New_3: (h, m, s) => newSpan(0, h, m, s, 0),
        New_4: (d, h, m, s) => newSpan(d, h, m, s, 0),
        New_5: (d, h, m, s, ms) => newSpan(d, h, m, s, ms),
        FromTicks_1: (t) => new JSpan(BigInt(t)),
        FromDays_1: (v) => spanOf(v, 864000000000),
        FromHours_1: (v) => spanOf(v, 36000000000),
        FromMinutes_1: (v) => spanOf(v, 600000000),
        FromSeconds_1: (v) => spanOf(v, 10000000),
        FromMilliseconds_1: (v) => spanOf(v, 10000),
        Parse_1: (s) => { const r = parseSpan(s); if (r === null) throw err('시간 간격 형식이 올바르지 않습니다.', 'InvalidFormat'); return r; },
        TryParse_1: (s) => parseSpan(s),
        Days_1: (t) => Number(t.t / TPD),
        Hours_1: (t) => Number(t.t / TPH % 24n),
        Minutes_1: (t) => Number(t.t / TPM % 60n),
        Seconds_1: (t) => Number(t.t / TPS % 60n),
        Milliseconds_1: (t) => Number(t.t / TPMS % 1000n),
        Ticks_1: (t) => lnorm(t.t),
        TotalDays_1: (t) => Number(t.t) / 864000000000,
        TotalHours_1: (t) => Number(t.t) / 36000000000,
        TotalMinutes_1: (t) => Number(t.t) / 600000000,
        TotalSeconds_1: (t) => Number(t.t) / 10000000,
        TotalMilliseconds_1: (t) => Number(t.t) / 10000,
        Duration_1: (t) => { if (t.t === I64_MIN) throw overflow(); return new JSpan(t.t < 0n ? -t.t : t.t); },
        Negate_1: (t) => { if (t.t === I64_MIN) throw overflow(); return new JSpan(-t.t); },
        Compare_2: dateCmp,
        Add_2: (a, b) => checkSpan(a.t + b.t),
        Subtract_2: (a, b) => checkSpan(a.t - b.t),
        Neg_1: (t) => { if (t.t === I64_MIN) throw overflow(); return new JSpan(-t.t); },
        Eq_2: (a, b) => a.t === b.t,
        Lt_2: (a, b) => a.t < b.t,
        Le_2: (a, b) => a.t <= b.t,
        Gt_2: (a, b) => a.t > b.t,
        Ge_2: (a, b) => a.t >= b.t,
    };
    const ClockLibrary = {
        Now_0: () => new JDate(localTicks(new Date())),
        UtcNow_0: () => new JDate(621355968000000000n + BigInt(Date.now()) * TPMS),
        Today_0: () => { const t = localTicks(new Date()); return new JDate(t - t % TPD); },
    };
    /** 스톱워치: 밀리초 (performance.now) */
    class JWatch extends JVal {
        constructor() { super(); this.run = false; this.begin = 0; this.acc = 0; }
        ms() { return this.acc + (this.run ? now() - this.begin : 0); }
        ticks() { return BigInt(Math.round(this.ms() * 10000)); }
        show() { return showSpan(this.ticks()); }
    }
    const StopwatchLibrary = {
        New_0: () => new JWatch(),
        StartNew_0: () => { const w = new JWatch(); w.run = true; w.begin = now(); return w; },
        Start_1: (w) => { if (!nn(w).run) { w.run = true; w.begin = now(); } },
        Stop_1: (w) => { if (nn(w).run) { w.acc += now() - w.begin; w.run = false; } },
        Reset_1: (w) => { nn(w).run = false; w.acc = 0; },
        Restart_1: (w) => { nn(w).acc = 0; w.run = true; w.begin = now(); },
        IsRunning_1: (w) => nn(w).run,
        Elapsed_1: (w) => new JSpan(nn(w).ticks()),
        ElapsedMilliseconds_1: (w) => Math.floor(nn(w).ms()),
    };

    // ---------- 문자 (.NET 규칙) ----------
    const isWhite = (code) => (code >= 9 && code <= 13) || code === 32 || code === 0x85 || code === 0xA0 || code === 0x1680 ||
        (code >= 0x2000 && code <= 0x200A) || code === 0x2028 || code === 0x2029 || code === 0x202F || code === 0x205F || code === 0x3000;
    const letter = /\p{L}/u, digit = /\p{Nd}/u, upper = /\p{Lu}/u, lower = /\p{Ll}/u;
    function upperChar(ch) {
        const u = ch.toUpperCase();
        return u.length === 1 ? u : ch;
    }
    function lowerChar(ch) {
        if (ch === 'İ') return 'i';
        const l = ch.toLowerCase();
        return l.length === 1 ? l : ch;
    }
    const mapChars = (s, f) => { let r = ''; for (let i = 0; i < s.length; i++) r += f(s[i]); return r; };

    function trimStart(s) { let i = 0; while (i < s.length && isWhite(s.charCodeAt(i))) i++; return s.slice(i); }
    function trimEnd(s) { let i = s.length; while (i > 0 && isWhite(s.charCodeAt(i - 1))) i--; return s.slice(0, i); }
    const str = (s) => { if (s === null) throw nullRef(); return s; };
    const list = (l) => { if (l === null) throw nullRef(); return l; };

    // ---------- 숫자 읽기 (Convert) ----------
    function parseInteger(s, min, max) {
        const t = trimEnd(trimStart(str(s)));
        if (!/^[+-]?[0-9]+$/.test(t)) throw format();
        const v = BigInt(t);
        if (v < BigInt(min) || v > BigInt(max)) throw overflow();
        return lnorm(v);
    }

    function parseReal(s) {
        let t = trimEnd(trimStart(str(s)));
        if (/^[+-]?(Infinity|∞)$/i.test(t)) return t[0] === '-' ? -Infinity : Infinity;
        if (/^[+-]?NaN$/i.test(t)) return NaN;
        if (!/^[+-]?([0-9][0-9,]*(\.[0-9]*)?|\.[0-9]+)([eE][+-]?[0-9]+)?$/.test(t)) throw format();
        return Number(t.replace(/,/g, ''));
    }

    // ---------- 정렬 (안정 정렬) ----------
    function sortInPlace(items, cmp) {
        const sorted = items.slice().sort(cmp);
        for (let i = 0; i < sorted.length; i++)
            items[i] = sorted[i];
    }
    /** 스크립트의 함수로 정렬 (.NET의 Library.Sorting과 비교하는 순서까지 같음). before(뒤, 앞): 뒤에 있던 값이 먼저 와야 하는지 */
    function mergeSort(items, before) {
        const a = items.slice(), left = new Array(a.length);
        function sort(lo, hi) {
            if (hi - lo <= 8) {
                for (let n = lo + 1; n < hi; n++) {
                    const x = a[n];
                    let p = n;
                    while (p > lo && before(x, a[p - 1])) { a[p] = a[p - 1]; p--; }
                    a[p] = x;
                }
                return;
            }
            const mid = lo + ((hi - lo) >> 1);
            sort(lo, mid);
            sort(mid, hi);
            if (!before(a[mid], a[mid - 1])) return;
            for (let i = lo; i < mid; i++) left[i] = a[i];
            let i = lo, j = mid, k = lo;
            while (i < mid && j < hi) a[k++] = before(a[j], left[i]) ? a[j++] : left[i++];
            while (i < mid) a[k++] = left[i++];
        }
        sort(0, a.length);
        return a;
    }
    function mergeSortInPlace(items, before) {
        const sorted = mergeSort(items, before);
        for (let i = 0; i < sorted.length; i++)
            items[i] = sorted[i];
    }
    const byFunction = (f) => (later, earlier) => f(later, earlier) < 0;

    function range(t, start, count) {
        if (count < 0) throw err('개수는 0 이상이어야 합니다.', 'InvalidArgument');
        limitCount(Number(count));
        const n = Number(count), s = start;
        if (n > 0) t.add(s, t.from(n - 1));
        const result = new Array(n);
        if (t === T.i64 && typeof s === 'number' && s + n <= MAX) {
            for (let i = 0; i < n; i++) result[i] = s + i;
            return result;
        }
        for (let i = 0; i < n; i++) result[i] = t.from(i64.add(s, i));
        return result;
    }

    const newList = (t, items) => t.float ? floats(items) : items;

    // ---------- 크기 상한 (Library.Limits와 같은 메시지, 잡을수 없음) ----------
    const limitFail = (message, code) => new JyunoFailure(message, 'limit', undefined, false, code);
    function limitLength(n) { if (n > c.maxString) throw limitFail(`문자열이 너무 깁니다. (최대 ${c.maxString}자)`, 'StringLength'); }
    function limitCount(n) { if (n > c.maxCount) throw limitFail(`원소가 너무 많습니다. (최대 ${c.maxCount}개)`, 'ItemCount'); }
    const checkedString = (s) => { limitLength(s.length); return s; };

    // ---------- 메모리 한도 (Execution.Memory와 같은 계산과 메시지) ----------
    const align8 = (n) => Math.ceil(n / 8) * 8;
    const arrayBytes = (n, u) => align8(24 + n * u);
    const bytesOf = (t) => (t && t.bytes) || 8;
    function sizeOf(shape, n, u) {
        switch (shape) {
            case 0: return align8(22 + 2 * n);
            case 1: return arrayBytes(n, u);
            case 2: case 5: return 32 + arrayBytes(n, u);
            case 3: return 80 + arrayBytes(n, 4) + arrayBytes(n, u);
            case 4: return 64 + arrayBytes(n, 4) + arrayBytes(n, u);
            case 6: return 48 + arrayBytes(n, u);
            case 8: return 48 + arrayBytes(n, 2);
            default: return u;
        }
    }
    function countOf(x, shape) {
        if (shape === 7) return 0;
        if (typeof x === 'string' || Array.isArray(x) || ArrayBuffer.isView(x)) return x.length;
        if (x instanceof JBuilder) return x.s.length;
        if (x instanceof JDict || x instanceof JSet) return x.s.count;
        if (x instanceof JQueue) return x.count;
        if (x instanceof JStack) return x.a.length;
        if (x instanceof JPQueue) return x.h.length;
        return 0;
    }
    function charge(bytes) {
        if (c.maxMemory > 0 && (c.memory += bytes) > c.maxMemory)
            throw memoryFail();
    }
    const memoryFail = () => new JyunoFailure(`메모리 한도를 넘었습니다. (한도 ${c.maxMemory}바이트)`, 'limit', undefined, true, 'Memory');
    /** 만든 값의 크기를 셈 (그대로 돌려줌) */
    function track(x, shape, unit) {
        if (c.maxMemory > 0 && x !== null && x !== undefined) charge(sizeOf(shape, countOf(x, shape), unit));
        return x;
    }
    const dictEntry = (tk, tv) => 4 + align8(8 + bytesOf(tk) + bytesOf(tv));
    const setEntry = (t) => 4 + align8(8 + bytesOf(t));
    /** 오래 걸리는 라이브러리 함수 안의 확인 (취소와 ttl) */
    const poll = () => { if (c.checks) slowTick(); };

    // ---------- 컬렉션 ----------
    // 키 비교는 .NET의 Equals: 숫자, 문자열, bool은 값(Map), 상자에 든 값과 구조체는 내용, 그 외는 같은 객체
    const ids = new WeakMap();
    let nextId = 1;
    function idOf(o) {
        let id = ids.get(o);
        if (id === undefined) { id = nextId++; ids.set(o, id); }
        return id;
    }
    let nanKeys = 0;
    // encKey가 만든 글이 해시일 뿐인지 (안에 ==를 선언한 객체가 있음)
    let loosely = false;
    /**
     * 값으로 비교하는 키의 문자열. inStruct: 구조체의 필드 (ScriptObject.FieldEquals처럼 NaN은 자신과도 다르므로
     * NaN이 든 구조체 키는 매번 다른 문자열: 같은 키로 합쳐지지 않고 다시 찾을수도 없음 (.NET과 같음))
     */
    function encKey(k, inStruct = false) {
        if (k === null || k === undefined) return 'z';
        switch (typeof k) {
            case 'number': return k !== k && inStruct ? 'N' + (nanKeys++) : 'n' + (k === 0 ? '0' : String(k));
            case 'string': return 's' + k.length + ':' + k;
            case 'boolean': return k ? 't' : 'f';
            case 'bigint': return 'b' + k;
        }
        if (k instanceof JBox) return 'x' + k.t.name + ':' + encKey(k.v, inStruct);
        // ==를 선언한 타입: 같은 글이라고 같은 키는 아니므로 자리에서 ==로 확인
        if (k instanceof JObj && k.$c.eq !== null) {
            loosely = true;
            return 'h' + (k.$c.hash === null ? 0 : k.$c.hash(k));
        }
        if (k instanceof JObj && k.$c.kind === 1) {
            let s = 'S' + idOf(k.$c) + '(';
            for (const f of k.$c.keys) s += encKey(k[f], true) + ',';
            return s + ')';
        }
        if (k instanceof JVal && k.key) return 'v' + k.key();
        return 'o' + idOf(k);
    }
    const byValue = (k) => k instanceof JBox || (k instanceof JObj && (k.$c.kind === 1 || k.$c.eq !== null)) || (k instanceof JVal && k.key);
    /**
     * .NET Dictionary/HashSet의 자리: 넣은 순서로 돌고, 지운 자리는 다음에 넣는 것이 (가장 최근에 지운 자리부터) 다시 씀
     */
    class Slots {
        constructor() { this.clear(); }
        clear() { this.k = []; this.v = []; this.live = []; this.free = []; this.count = 0; this.m = new Map(); this.e = null; this.h = null; }
        where(k) {
            if (!byValue(k)) return [this.m, k];
            const outer = loosely;
            loosely = false;
            const key = encKey(k), hash = loosely;
            loosely = outer;
            // h: 해시 → 자리들 (==로 확인)
            if (hash) { if (this.h === null) this.h = new Map(); return [this.h, key]; }
            if (this.e === null) this.e = new Map();
            return [this.e, key];
        }
        index(k) { const [m, key] = this.where(k); return this.find(m, key, k); }
        find(m, key, k) {
            const i = m.get(key);
            if (i === undefined) return -1;
            if (m !== this.h) return i;
            for (const j of i) if (objectEquals(this.k[j], k)) return j;
            return -1;
        }
        add(k, v) {
            limitCount(this.count + 1);
            let i;
            if (this.free.length > 0) i = this.free.pop();
            else { i = this.k.length; this.k.push(undefined); this.v.push(undefined); this.live.push(false); }
            this.k[i] = k; this.v[i] = v; this.live[i] = true; this.count++;
            const [m, key] = this.where(k);
            if (m !== this.h) m.set(key, i);
            else if (m.has(key)) m.get(key).push(i);
            else m.set(key, [i]);
        }
        remove(k) {
            const [m, key] = this.where(k);
            const i = this.find(m, key, k);
            if (i < 0) return false;
            const all = m === this.h ? m.get(key) : null;
            if (all !== null && all.length > 1) all.splice(all.indexOf(i), 1);
            else m.delete(key);
            this.k[i] = undefined; this.v[i] = undefined; this.live[i] = false;
            this.free.push(i);
            this.count--;
            return true;
        }
        keys() { const r = []; for (let i = 0; i < this.k.length; i++) if (this.live[i]) r.push(this.k[i]); return r; }
        values() { const r = []; for (let i = 0; i < this.k.length; i++) if (this.live[i]) r.push(this.v[i]); return r; }
    }
    const coll = (x) => { if (x === null || x === undefined) throw nullRef(); return x; };
    const noKey = (t, k) => err(`키 '${t.show(k)}'이(가) 없습니다.`, 'NotFound');
    const nk = (k) => { if (k === null || k === undefined) throw err('키는 null일수 없습니다.', 'NullValue'); return k; };

    class JDict extends JVal {
        constructor(tk, tv) { super(); this.tk = tk; this.tv = tv; this.s = new Slots(); }
        show() {
            const s = this.s;
            if (s.count === 0) return '[:]';
            let r = '[', first = true;
            for (let i = 0; i < s.k.length; i++) {
                if (!s.live[i]) continue;
                if (!first) r += ', ';
                first = false;
                r = shown(r + this.tk.show(s.k[i]) + ': ' + this.tv.show(s.v[i]));
            }
            return shown(r + ']');
        }
        get(k) { const i = this.s.index(nk(k)); if (i < 0) throw noKey(this.tk, k); return this.s.v[i]; }
        set(k, v) { const i = this.s.index(nk(k)); if (i < 0) this.s.add(k, v); else this.s.v[i] = v; }
        copy() { const d = new JDict(this.tk, this.tv); const s = this.s; for (let i = 0; i < s.k.length; i++) if (s.live[i]) d.s.add(s.k[i], s.v[i]); return d; }
    }
    /** KeyValuePair (값 타입: 내용으로 비교) */
    class JPair extends JVal {
        constructor(k, v, tk, tv) { super(); this.Key = k; this.Value = v; this.tk = tk; this.tv = tv; }
        show() { return shown(this.tk.show(this.Key) + ': ' + this.tv.show(this.Value)); }
        equals(o) { return o instanceof JPair && this.tk.eq(this.Key, o.Key) && this.tv.eq(this.Value, o.Value); }
        key() { return encKey(this.Key) + '|' + encKey(this.Value); }
    }
    class JSet extends JVal {
        constructor(t) { super(); this.t = t; this.s = new Slots(); }
        show() { return showItems(this.t, this.s.keys()); }
        has(x) { return this.s.index(x) >= 0; }
        add(x) { if (this.has(x)) return false; this.s.add(x, true); return true; }
        copy() { const r = new JSet(this.t); for (const x of this.s.keys()) r.s.add(x, true); return r; }
    }
    class JQueue extends JVal {
        constructor(t) { super(); this.t = t; this.a = []; this.h = 0; }
        get count() { return this.a.length - this.h; }
        items() { return this.a.slice(this.h); }
        show() { return showItems(this.t, this.items()); }
        dequeue() {
            if (this.count === 0) throw err('큐가 비어 있습니다.', 'EmptyCollection');
            const x = this.a[this.h];
            this.a[this.h++] = undefined;
            if (this.h > 32 && this.h * 2 > this.a.length) { this.a = this.a.slice(this.h); this.h = 0; }
            return x;
        }
    }
    class JStack extends JVal {
        constructor(t) { super(); this.t = t; this.a = []; }
        items() { return this.a.slice().reverse(); }
        show() { return showItems(this.t, this.items()); }
    }
    /** 우선순위 큐: 우선순위가 작은 것부터, 같으면 먼저 넣은 것부터 */
    class JPQueue extends JVal {
        constructor(t, tp) { super(); this.t = t; this.tp = tp; this.h = []; this.seq = 0; }
        cmp(a, b) { const r = this.tp.cmp(a.p, b.p); return r !== 0 ? r : a.s - b.s; }
        push(x, p) {
            limitCount(this.h.length + 1);
            const h = this.h, n = { x, p, s: this.seq++ };
            let i = h.length;
            h.push(n);
            while (i > 0) {
                const parent = (i - 1) >> 1;
                if (this.cmp(n, h[parent]) >= 0) break;
                h[i] = h[parent];
                i = parent;
            }
            h[i] = n;
        }
        top() { if (this.h.length === 0) throw err('우선순위 큐가 비어 있습니다.', 'EmptyCollection'); return this.h[0]; }
        pop() {
            const top = this.top(), h = this.h, last = h.pop();
            if (h.length > 0) {
                let i = 0;
                const n = h.length;
                while (true) {
                    const l = i * 2 + 1;
                    if (l >= n) break;
                    const r = l + 1;
                    const m = r < n && this.cmp(h[r], h[l]) < 0 ? r : l;
                    if (this.cmp(h[m], last) >= 0) break;
                    h[i] = h[m];
                    i = m;
                }
                h[i] = last;
            }
            return top.x;
        }
        items() { return this.h.slice().sort((a, b) => this.cmp(a, b)).map((n) => n.x); }
        show() { return showItems(this.t, this.items()); }
    }
    function showItems(t, items) {
        let r = '[';
        for (let i = 0; i < items.length; i++) r = shown(r + (i > 0 ? ', ' : '') + t.show(items[i]));
        return shown(r + ']');
    }
    const includes = (t, items, x) => { for (const y of items) if (t.eq(y, x)) return true; return false; };

    const setAdd = (t, s, x) => { if (!s.add(x)) return false; if (c.maxMemory > 0) charge(setEntry(t)); return true; };
    const Collections = {
        DictionaryLibrary: {
            New_0: (tk, tv) => new JDict(tk, tv),
            FromLists_2: (tk, tv, ks, vs) => { const d = new JDict(tk, tv); for (let i = 0; i < ks.length; i++) d.set(ks[i], vs[i]); return d; },
            Get_2: (tk, tv, d, k) => coll(d).get(k),
            Set_3: (tk, tv, d, k, v) => { const n = coll(d).s.count; d.set(k, v); if (c.maxMemory > 0 && d.s.count > n) charge(dictEntry(tk, tv)); },
            Add_3: (tk, tv, d, k, v) => { if (coll(d).s.index(nk(k)) >= 0) throw err(`키 '${tk.show(k)}'이(가) 이미 있습니다.`, 'DuplicateKey'); d.s.add(k, v); if (c.maxMemory > 0) charge(dictEntry(tk, tv)); },
            TryAdd_3: (tk, tv, d, k, v) => { if (coll(d).s.index(nk(k)) >= 0) return false; d.s.add(k, v); if (c.maxMemory > 0) charge(dictEntry(tk, tv)); return true; },
            Remove_2: (tk, tv, d, k) => coll(d).s.remove(nk(k)),
            ContainsKey_2: (tk, tv, d, k) => coll(d).s.index(nk(k)) >= 0,
            ContainsValue_2: (tk, tv, d, v) => includes(tv, coll(d).s.values(), v),
            GetOrDefault_3: (tk, tv, d, k, def) => { const i = coll(d).s.index(nk(k)); return i < 0 ? def : d.s.v[i]; },
            Count_1: (tk, tv, d) => coll(d).s.count,
            Keys_1: (tk, tv, d) => newList(tk, coll(d).s.keys()),
            Values_1: (tk, tv, d) => newList(tv, coll(d).s.values()),
            Clear_1: (tk, tv, d) => { coll(d).s.clear(); },
            Copy_1: (tk, tv, d) => coll(d).copy(),
            ToList_1: (tk, tv, d) => { const s = coll(d).s, r = []; for (let i = 0; i < s.k.length; i++) if (s.live[i]) r.push(new JPair(s.k[i], s.v[i], tk, tv)); return r; },
        },
        KeyValuePairLibrary: {
            Key_1: (tk, tv, p) => p.Key,
            Value_1: (tk, tv, p) => p.Value,
        },
        HashSetLibrary: {
            New_0: (t) => new JSet(t),
            Add_2: (t, s, x) => setAdd(t, coll(s), x),
            Remove_2: (t, s, x) => coll(s).s.remove(x),
            Contains_2: (t, s, x) => coll(s).has(x),
            Count_1: (t, s) => coll(s).s.count,
            Clear_1: (t, s) => { coll(s).s.clear(); },
            Copy_1: (t, s) => coll(s).copy(),
            ToList_1: (t, s) => newList(t, coll(s).s.keys()),
            UnionWith_2: (t, s, o) => { coll(s); for (const x of coll(o).s.keys()) setAdd(t, s, x); },
            IntersectWith_2: (t, s, o) => { coll(o); for (const x of coll(s).s.keys()) if (!o.has(x)) s.s.remove(x); },
            ExceptWith_2: (t, s, o) => { coll(s); for (const x of coll(o).s.keys()) s.s.remove(x); },
            IsSubsetOf_2: (t, s, o) => { coll(o); return coll(s).s.keys().every((x) => o.has(x)); },
            IsSupersetOf_2: (t, s, o) => { coll(s); return coll(o).s.keys().every((x) => s.has(x)); },
            Overlaps_2: (t, s, o) => { coll(o); return coll(s).s.keys().some((x) => o.has(x)); },
            SetEquals_2: (t, s, o) => coll(s).s.count === coll(o).s.count && s.s.keys().every((x) => o.has(x)),
        },
        QueueLibrary: {
            New_0: (t) => new JQueue(t),
            Enqueue_2: (t, q, x) => { limitCount(coll(q).count + 1); if (c.maxMemory > 0) charge(bytesOf(t)); q.a.push(x); },
            Dequeue_1: (t, q) => coll(q).dequeue(),
            Peek_1: (t, q) => { if (coll(q).count === 0) throw err('큐가 비어 있습니다.', 'EmptyCollection'); return q.a[q.h]; },
            Count_1: (t, q) => coll(q).count,
            Contains_2: (t, q, x) => includes(t, coll(q).items(), x),
            Clear_1: (t, q) => { coll(q).a = []; q.h = 0; },
            Copy_1: (t, q) => { const r = new JQueue(t); r.a = coll(q).items(); return r; },
            ToList_1: (t, q) => newList(t, coll(q).items()),
        },
        StackLibrary: {
            New_0: (t) => new JStack(t),
            Push_2: (t, s, x) => { limitCount(coll(s).a.length + 1); if (c.maxMemory > 0) charge(bytesOf(t)); s.a.push(x); },
            Pop_1: (t, s) => { if (coll(s).a.length === 0) throw err('스택이 비어 있습니다.', 'EmptyCollection'); return s.a.pop(); },
            Peek_1: (t, s) => { if (coll(s).a.length === 0) throw err('스택이 비어 있습니다.', 'EmptyCollection'); return s.a[s.a.length - 1]; },
            Count_1: (t, s) => coll(s).a.length,
            Contains_2: (t, s, x) => includes(t, coll(s).a, x),
            Clear_1: (t, s) => { coll(s).a = []; },
            Copy_1: (t, s) => { const r = new JStack(t); r.a = coll(s).a.slice(); return r; },
            ToList_1: (t, s) => newList(t, coll(s).items()),
        },
        PriorityQueueLibrary: {
            New_0: (t, tp) => new JPQueue(t, tp),
            Enqueue_3: (t, tp, q, x, p) => { coll(q).push(x, p); if (c.maxMemory > 0) charge(align8(8 + bytesOf(t) + bytesOf(tp))); },
            Dequeue_1: (t, tp, q) => coll(q).pop(),
            Peek_1: (t, tp, q) => coll(q).top().x,
            PeekPriority_1: (t, tp, q) => coll(q).top().p,
            Count_1: (t, tp, q) => coll(q).h.length,
            Contains_2: (t, tp, q, x) => includes(t, coll(q).h.map((n) => n.x), x),
            Clear_1: (t, tp, q) => { coll(q).h = []; },
            Copy_1: (t, tp, q) => { const r = new JPQueue(t, tp); r.h = coll(q).h.slice(); r.seq = q.seq; return r; },
            ToList_1: (t, tp, q) => newList(t, coll(q).items()),
        },
    };

    // ---------- Json (.NET의 JsonParser, JsonWriter, JsonReader와 같은 규칙과 메시지) ----------
    /** Json 값. k: 0 null, 1 bool, 2 숫자(원문), 3 문자열, 4 배열, 5 객체 (keys: 키 순서, index: 키 → 자리) */
    class JJson extends JVal {
        constructor(k, v, keys, index) { super(); this.k = k; this.v = v; this.keys = keys; this.index = index; }
        show() { return jsonWrite(this, 0, null); }
    }
    const J_NULL = new JJson(0, null), J_TRUE = new JJson(1, true), J_FALSE = new JJson(1, false);
    const jsonKinds = ['null', 'bool', 'number', 'string', 'array', 'object'];
    const tooDeep = () => err(`Json이 너무 깊습니다. (최대 ${c.maxJsonDepth}단계)`, 'InvalidArgument');

    function jsonParse(s) {
        if (s === null || s === undefined) throw nullRef();
        const n = s.length;
        let i = 0, depth = 0;
        const fail = (reason, at) => {
            let line = 1, col = 1;
            for (let k = 0; k < at && k < n; k++) {
                if (s.charCodeAt(k) === 10) { line++; col = 1; }
                else col++;
            }
            return err(`Json 형식이 올바르지 않습니다: ${reason} (${line}줄 ${col}칸)`, 'InvalidFormat');
        };
        const display = (ch) => { const x = ch.charCodeAt(0); return x < 0x20 ? '\\u' + x.toString(16).toUpperCase().padStart(4, '0') : ch; };
        const unexpected = (at) => at >= n ? fail('Json이 중간에 끝났습니다', at) : fail(`'${display(s[at])}'을(를) 예상하지 못했습니다`, at);
        const skip = () => {
            while (i < n) {
                const x = s.charCodeAt(i);
                if (x === 32 || x === 9 || x === 10 || x === 13) i++;
                else break;
            }
        };
        const isDigit = (k) => { if (k >= n) return false; const x = s.charCodeAt(k); return x >= 48 && x <= 57; };
        const digits = () => { while (isDigit(i)) i++; };
        const hex = (ch) => { const x = ch.charCodeAt(0); return x >= 48 && x <= 57 ? x - 48 : x >= 97 && x <= 102 ? x - 87 : x >= 65 && x <= 70 ? x - 55 : -1; };
        function word(w) {
            for (let k = 0; k < w.length; k++)
                if (i + k >= n || s[i + k] !== w[k]) throw unexpected(i + k);
            i += w.length;
        }
        function number() {
            const start = i;
            if (s[i] === '-') i++;
            if (i < n && s[i] === '0') i++;
            else if (i < n && s[i] >= '1' && s[i] <= '9') digits();
            else throw fail('숫자 형식이 잘못되었습니다', i);
            if (i < n && s[i] === '.') {
                i++;
                if (!isDigit(i)) throw fail('숫자 형식이 잘못되었습니다', i);
                digits();
            }
            if (i < n && (s[i] === 'e' || s[i] === 'E')) {
                i++;
                if (i < n && (s[i] === '+' || s[i] === '-')) i++;
                if (!isDigit(i)) throw fail('숫자 형식이 잘못되었습니다', i);
                digits();
            }
            return s.slice(start, i);
        }
        function str() {
            i++;
            const start = i;
            while (i < n) {
                const x = s.charCodeAt(i);
                if (x === 34 || x === 92 || x < 0x20) break;
                i++;
            }
            if (i < n && s.charCodeAt(i) === 34) return s.slice(start, i++);
            let r = s.slice(start, i);
            while (true) {
                if (i >= n) throw unexpected(i);
                const x = s.charCodeAt(i);
                if (x === 34) { i++; return r; }
                if (x < 0x20) throw fail('문자열 안에 제어 문자가 있습니다', i);
                if (x !== 92) { r += s[i++]; continue; }
                const at = i;
                if (i + 1 >= n) throw unexpected(i + 1);
                const e = s[i + 1];
                i += 2;
                switch (e) {
                    case '"': r += '"'; break;
                    case '\\': r += '\\'; break;
                    case '/': r += '/'; break;
                    case 'b': r += '\b'; break;
                    case 'f': r += '\f'; break;
                    case 'n': r += '\n'; break;
                    case 'r': r += '\r'; break;
                    case 't': r += '\t'; break;
                    case 'u': {
                        let code = 0;
                        for (let k = 0; k < 4; k++) {
                            if (i >= n) throw unexpected(i);
                            const h = hex(s[i]);
                            if (h < 0) throw fail('잘못된 이스케이프입니다', at);
                            code = code * 16 + h;
                            i++;
                        }
                        r += String.fromCharCode(code);
                        break;
                    }
                    default: throw fail('잘못된 이스케이프입니다', at);
                }
            }
        }
        function enter() {
            if (++depth > c.maxJsonDepth) throw tooDeep();
            if ((depth & 15) === 0) poll();
        }
        function value() {
            if (i >= n) throw unexpected(i);
            const ch = s[i];
            switch (ch) {
                case 'n': word('null'); return J_NULL;
                case 't': word('true'); return J_TRUE;
                case 'f': word('false'); return J_FALSE;
                case '"': return new JJson(3, str());
                case '[': return array();
                case '{': return object();
            }
            if (ch === '-' || (ch >= '0' && ch <= '9')) return new JJson(2, number());
            throw unexpected(i);
        }
        function array() {
            enter();
            i++;
            const items = [];
            skip();
            if (i < n && s[i] === ']') { i++; depth--; return new JJson(4, items); }
            while (true) {
                skip();
                items.push(value());
                skip();
                if (i < n && s[i] === ',') { i++; continue; }
                if (i < n && s[i] === ']') { i++; depth--; return new JJson(4, items); }
                throw unexpected(i);
            }
        }
        function object() {
            enter();
            i++;
            const keys = [], values = [], index = new Map();
            skip();
            if (i < n && s[i] === '}') { i++; depth--; return new JJson(5, values, keys, index); }
            while (true) {
                skip();
                if (!(i < n && s[i] === '"')) throw unexpected(i);
                const key = str();
                skip();
                if (!(i < n && s[i] === ':')) throw unexpected(i);
                i++;
                skip();
                const v = value();
                // 같은 키가 또 나오면 처음 자리에 나중 값
                const at = index.get(key);
                if (at !== undefined) values[at] = v;
                else { index.set(key, keys.length); keys.push(key); values.push(v); }
                skip();
                if (i < n && s[i] === ',') { i++; continue; }
                if (i < n && s[i] === '}') { i++; depth--; return new JJson(5, values, keys, index); }
                throw unexpected(i);
            }
        }
        skip();
        const v = value();
        skip();
        if (i < n) throw fail('Json 값 뒤에 다른 내용이 있습니다', i);
        return v;
    }

    /** 값 → Json 문자열 (JSON.stringify의 모양, 숫자는 출력과 같은 모양). t: 값의 타입 (float인지) */
    function jsonWrite(value, indent, t) {
        if (indent < 0 || indent > 10) throw err('들여쓰기는 0부터 10까지입니다.', 'InvalidArgument');
        const max = c.maxJsonDepth;
        let out = '', count = 0;
        const tooLong = () => limitFail(`문자열이 너무 깁니다. (최대 ${c.maxString}자)`, 'StringLength');
        const nl = (depth) => '\n' + ' '.repeat(depth * indent);
        const open = (ch, depth) => { if (depth + 1 > max) throw tooDeep(); out += ch; };
        const close = (ch, n, depth) => { if (n > 0 && indent > 0) out += nl(depth); out += ch; };
        function item(k, v, depth, f) {
            if (k > 0) out += ',';
            if (indent > 0) out += nl(depth);
            write(v, depth, f);
        }
        function member(k, key, v, depth, f) {
            if (k > 0) out += ',';
            if (indent > 0) out += nl(depth);
            quote(key);
            out += indent > 0 ? ': ' : ':';
            write(v, depth, f);
        }
        // JSON.stringify와 같은 이스케이프 (짝 없는 서로게이트는 \udxxx)
        function quote(s) {
            let r = '"';
            for (let k = 0; k < s.length; k++) {
                const x = s.charCodeAt(k);
                switch (x) {
                    case 34: r += '\\"'; continue;
                    case 92: r += '\\\\'; continue;
                    case 8: r += '\\b'; continue;
                    case 12: r += '\\f'; continue;
                    case 10: r += '\\n'; continue;
                    case 13: r += '\\r'; continue;
                    case 9: r += '\\t'; continue;
                }
                if (x < 0x20) r += '\\u' + x.toString(16).padStart(4, '0');
                else if (x >= 0xD800 && x <= 0xDBFF) {
                    const y = k + 1 < s.length ? s.charCodeAt(k + 1) : 0;
                    if (y >= 0xDC00 && y <= 0xDFFF) { r += s[k] + s[k + 1]; k++; }
                    else r += '\\u' + x.toString(16);
                }
                else if (x >= 0xDC00 && x <= 0xDFFF) r += '\\u' + x.toString(16);
                else r += s[k];
            }
            out += r + '"';
            if (out.length > c.maxString) throw tooLong();
        }
        function items(list, depth, f) {
            open('[', depth);
            for (let k = 0; k < list.length; k++) item(k, list[k], depth + 1, f);
            close(']', list.length, depth);
        }
        function json(j, depth) {
            switch (j.k) {
                case 0: out += 'null'; return;
                case 1: out += j.v ? 'true' : 'false'; return;
                case 2: out += j.v; return;
                case 3: quote(j.v); return;
                case 4: items(j.v, depth, false); return;
                default:
                    open('{', depth);
                    for (let k = 0; k < j.keys.length; k++) member(k, j.keys[k], j.v[k], depth + 1, false);
                    close('}', j.keys.length, depth);
            }
        }
        function write(v, depth, f) {
            if (out.length > c.maxString) throw tooLong();
            if ((++count & 255) === 0) poll();
            if (v === null || v === undefined) { out += 'null'; return; }
            switch (typeof v) {
                case 'boolean': out += v ? 'true' : 'false'; return;
                case 'string': quote(v); return;
                case 'bigint': out += v.toString(); return;
                case 'number':
                    if (!Number.isFinite(v)) throw err('Json에는 NaN과 Infinity를 쓸수 없습니다.', 'InvalidArgument');
                    out += f ? showFloat(v) : showDouble(v);
                    return;
                case 'function': throw err('함수는 Json으로 바꿀수 없습니다.', 'InvalidArgument');
            }
            if (v instanceof JBox) { count--; write(v.v, depth, !!v.t.float); return; }
            if (v instanceof JJson) { json(v, depth); return; }
            if (v instanceof JDate) { quote(showDate(v, 'T')); return; }
            if (v instanceof JSpan) { quote(v.show()); return; }
            if (v instanceof JObj) {
                const cls = v.$c;
                open('{', depth);
                for (let k = 0; k < cls.keys.length; k++) member(k, cls.fields[k], v[cls.keys[k]], depth + 1, !!cls.floats[k]);
                close('}', cls.keys.length, depth);
                return;
            }
            if (Array.isArray(v)) { items(v, depth, !!v.$f); return; }
            if (v instanceof JDict) {
                const s = v.s, fv = !!v.tv.float;
                open('{', depth);
                let k = 0;
                for (let i = 0; i < s.k.length; i++)
                    if (s.live[i]) member(k++, v.tk.show(s.k[i]), s.v[i], depth + 1, fv);
                close('}', k, depth);
                return;
            }
            if (v instanceof JPair) {
                open('{', depth);
                member(0, 'Key', v.Key, depth + 1, !!v.tk.float);
                member(1, 'Value', v.Value, depth + 1, !!v.tv.float);
                close('}', 2, depth);
                return;
            }
            if (v instanceof JSet) { items(v.s.keys(), depth, !!v.t.float); return; }
            if (v instanceof JQueue || v instanceof JStack || v instanceof JPQueue) { items(v.items(), depth, !!v.t.float); return; }
            if (v instanceof ErrorValue) { quote(v.Message); return; }
            throw err('이 값은 Json으로 바꿀수 없습니다.', 'InvalidArgument');
        }
        write(value, 0, !!(t && t.float));
        return out;
    }

    // Json 값 → 스크립트 값 (모양을 따라). 모양: { k: 종류, n: 타입 이름, e: 원소, key: 키, c: 클래스, d: 타입 }
    const S = (k, n, e, key, c, d) => ({ k, n, e, key, c, d });
    const SH = {
        string: S('string', 'string', null, null, null, T.string), bool: S('bool', 'bool', null, null, null, T.bool),
        int: S('int', 'int', null, null, null, T.i32), long: S('long', 'long', null, null, null, T.i64),
        double: S('double', 'double', null, null, null, T.f64), bigint: S('bigint', 'bigint', null, null, null, T.big),
    };
    const jsonDescribe = (j) => j.k === 0 ? 'null' : j.k === 1 ? (j.v ? 'true' : 'false') : j.k === 2 ? '숫자 ' + j.v : j.k === 3 ? '문자열' : j.k === 4 ? '배열' : '객체';
    const isJsonInteger = (t) => /^-?(0|[1-9][0-9]*)$/.test(t);
    const isJsonNumber = (t) => /^-?(0|[1-9][0-9]*)(\.[0-9]+)?([eE][+-]?[0-9]+)?$/.test(t);
    function jsonInteger(text, kind) {
        if (!isJsonInteger(text) || text.length > 21) return null;
        const v = BigInt(text);
        const [min, max] = ranges[kind];
        if (v < min || v > max) return null;
        return kind === 'long' ? lnorm(v) : kind === 'ulong' ? unorm(v) : Number(v);
    }
    function jsonBig(text) {
        // 자릿수로 먼저 거름 (아주 긴 숫자를 바꾸지 않음)
        const digits = text.length - (text[0] === '-' ? 1 : 0);
        if (digits > Math.floor(c.maxBits * 30103 / 100000) + 2) throw tooBig();
        const v = BigInt(text);
        if (bitLength(v) > c.maxBits) throw tooBig();
        return v;
    }
    /** Dictionary의 키 (Json 객체의 키는 문자열, 바꿀수 없으면 null) */
    function jsonKey(key, s) {
        let r;
        switch (s.k) {
            case 'string': r = key; break;
            case 'char': r = key.length === 1 ? key : null; break;
            case 'bool': r = key === 'true' ? true : key === 'false' ? false : null; break;
            case 'bigint': r = isJsonInteger(key) ? jsonBig(key) : null; break;
            case 'double': r = isJsonNumber(key) ? Number(key) : null; break;
            case 'float': r = isJsonNumber(key) ? Math.fround(Number(key)) : null; break;
            case 'nullable': return jsonKey(key, s.e);
            default: r = ranges[s.k] ? jsonInteger(key, s.k) : null;
        }
        return r;
    }
    // object로 읽을 때: 정수 모양이고 long에 들어가면 long, 아니면 double, 배열은 List<object?>, 객체는 Dictionary<string, object?>
    function jsonNatural(j) {
        switch (j.k) {
            case 0: return null;
            case 1: case 3: return j.v;
            case 2: { const v = jsonInteger(j.v, 'long'); return v !== null ? box(v, T.i64) : box(Number(j.v), T.f64); }
            case 4: return j.v.map(jsonNatural);
            default: {
                const d = new JDict(T.string, T.obj);
                for (let k = 0; k < j.keys.length; k++) d.set(j.keys[k], jsonNatural(j.v[k]));
                return d;
            }
        }
    }
    /** 모양을 따라 읽음. path: 지금 읽는 자리 ($.Items[2]처럼 오류 메시지에 넣음) */
    function jsonRead(j, s, path) {
        const fail = (message) => err(path.length === 0 ? message : '$' + path.join('') + ': ' + message, 'InvalidFormat');
        const mismatch = () => fail(`Json의 ${jsonDescribe(j)}을(를) '${s.n}'(으)로 바꿀수 없습니다.`);
        const at = (part, x, shape) => { path.push(part); const v = jsonRead(x, shape, path); path.pop(); return v; };
        switch (s.k) {
            case 'json': return j;
            case 'object': return jsonNatural(j);
            case 'nullable': return j.k === 0 ? null : jsonRead(j, s.e, path);
        }
        if (j.k === 0) throw fail(`Json의 null을 '${s.n}'에 넣을수 없습니다.`);
        switch (s.k) {
            case 'bool': if (j.k !== 1) throw mismatch(); return j.v;
            case 'string': if (j.k !== 3) throw mismatch(); return j.v;
            case 'char': if (j.k !== 3 || j.v.length !== 1) throw mismatch(); return j.v;
            case 'sbyte': case 'byte': case 'short': case 'ushort': case 'int': case 'uint': case 'long': case 'ulong': {
                const v = j.k === 2 ? jsonInteger(j.v, s.k) : null;
                if (v === null) throw mismatch();
                return v;
            }
            case 'bigint': if (j.k !== 2 || !isJsonInteger(j.v)) throw mismatch(); return jsonBig(j.v);
            case 'double': if (j.k !== 2) throw mismatch(); return Number(j.v);
            case 'float': if (j.k !== 2) throw mismatch(); return Math.fround(Number(j.v));
            case 'datetime': case 'timespan': {
                const r = j.k === 3 ? (s.k === 'datetime' ? parseDate(j.v) : parseSpan(j.v)) : null;
                if (r === null) throw mismatch();
                return r;
            }
            case 'list': case 'array': {
                if (j.k !== 4) throw mismatch();
                const r = new Array(j.v.length);
                for (let k = 0; k < r.length; k++) r[k] = at('[' + k + ']', j.v[k], s.e);
                return newList(s.e.d, r);
            }
            case 'set': {
                if (j.k !== 4) throw mismatch();
                const r = new JSet(s.e.d);
                for (let k = 0; k < j.v.length; k++) r.add(at('[' + k + ']', j.v[k], s.e));
                return r;
            }
            case 'dict': {
                if (j.k !== 5) throw mismatch();
                const d = new JDict(s.key.d, s.e.d);
                for (let k = 0; k < j.keys.length; k++) {
                    path.push('.' + j.keys[k]);
                    const key = jsonKey(j.keys[k], s.key);
                    if (key === null) throw fail(`Json 키 '${j.keys[k]}'을(를) '${s.key.n}'(으)로 바꿀수 없습니다.`);
                    d.set(key, jsonRead(j.v[k], s.e, path));
                    path.pop();
                }
                return d;
            }
            case 'class': {
                const cls = s.c;
                if (cls.kind === 2) throw fail(`인터페이스 '${s.n}'은(는) Json에서 만들수 없습니다.`);
                if (j.k !== 5) throw mismatch();
                const o = cls.make();
                const shapes = cls.fieldShapes || (cls.fieldShapes = cls.shapes());
                for (let k = 0; k < j.keys.length; k++) {
                    const f = cls.fields.indexOf(j.keys[k]);
                    if (f >= 0) o[cls.keys[f]] = at('.' + j.keys[k], j.v[k], shapes[f]);
                }
                return o;
            }
        }
        throw fail(`'${s.n}'은(는) Json에서 읽을수 없습니다.`);
    }
    const jnn = (j) => { if (j === null || j === undefined) throw nullRef(); return j; };
    const jobj = (j) => { if (jnn(j).k !== 5) throw err('Json 값이 객체가 아닙니다.', 'InvalidCast'); return j; };
    const jitems = (j) => { if (jnn(j).k !== 4 && j.k !== 5) throw err('Json 값이 배열이나 객체가 아닙니다.', 'InvalidCast'); return j.v; };
    // 메모리 한도: 읽은 값의 크기는 글자 하나에 8바이트로 어림 (.NET과 같음)
    const jsonCharge = (s) => { if (c.maxMemory > 0 && typeof s === 'string') charge(8 * s.length + 32); return s; };
    const JsonLibrary = {
        Parse_1: (s) => jsonParse(jsonCharge(s)),
        Stringify_1: (t, v) => jsonWrite(v, 0, t),
        Stringify_2: (t, v, indent) => jsonWrite(v, indent, t),
        Deserialize_2: (t, shape, x) => jsonRead(x instanceof JJson ? x : jsonParse(jsonCharge(x)), shape, []),
    };
    const JsonValueLibrary = {
        Kind_1: (j) => jsonKinds[jnn(j).k],
        IsNull_1: (j) => jnn(j).k === 0,
        Item_2: (j, x) => {
            if (typeof x === 'number') {
                if (jnn(j).k !== 4) throw err('Json 값이 배열이 아닙니다.', 'InvalidCast');
                if (x < 0 || x >= j.v.length) throw index();
                return j.v[x];
            }
            const at = jobj(j).index.get(nk(x));
            if (at === undefined) throw err(`키 '${x}'이(가) 없습니다.`, 'NotFound');
            return j.v[at];
        },
        Get_2: (j, key) => { const at = jobj(j).index.get(nk(key)); return at === undefined ? null : j.v[at]; },
        Has_2: (j, key) => jobj(j).index.has(nk(key)),
        Count_1: (j) => jitems(j).length,
        Keys_1: (j) => jobj(j).keys.slice(),
        Items_1: (j) => jitems(j).slice(),
        String_1: (j) => jsonRead(jnn(j), SH.string, []),
        Bool_1: (j) => jsonRead(jnn(j), SH.bool, []),
        Int_1: (j) => jsonRead(jnn(j), SH.int, []),
        Long_1: (j) => jsonRead(jnn(j), SH.long, []),
        Double_1: (j) => jsonRead(jnn(j), SH.double, []),
        BigInt_1: (j) => jsonRead(jnn(j), SH.bigint, []),
    };

    // ---------- 서식 (TextFormat과 같은 규칙: 정확한 십진수로 계산) ----------
    const badFmt = () => err('서식 문자열이 올바르지 않습니다.', 'InvalidFormat');
    const f64v = new DataView(new ArrayBuffer(8));
    const p10 = (k) => 10n ** BigInt(k);
    /** 숫자 → { neg, digits(BigInt), exp, integral, bits } (|값| = digits × 10^exp), 숫자가 아니면 null */
    function numOf(t, v) {
        if (v === null || v === undefined || !t) return null;
        if (t.inner) t = t.inner;
        if (t === T.f32 || t === T.f64) return realNum(v);
        const bits = t === T.i8 ? 8 : t === T.i16 ? 16 : t === T.i32 ? 32 : t === T.i64 ? 64 : 0;
        if (bits || t === T.u8 || t === T.u16 || t === T.u32 || t === T.u64 || t === T.big) {
            const b = BigInt(v);
            return { neg: b < 0n, digits: b < 0n ? -b : b, exp: 0, integral: true, bits };
        }
        return null;
    }
    function realNum(d) {
        if (d !== d) return { special: 'NaN' };
        if (d === Infinity || d === -Infinity) return { special: d > 0 ? 'Infinity' : '-Infinity' };
        f64v.setFloat64(0, d);
        const hi = f64v.getUint32(0), lo = f64v.getUint32(4);
        let e = (hi >>> 20) & 0x7FF;
        let m = (BigInt(hi & 0xFFFFF) << 32n) | BigInt(lo);
        if (e === 0) e = 1; else m |= 1n << 52n;
        e -= 1075;
        const n = { neg: (hi >>> 31) === 1, digits: 0n, exp: 0, integral: false, bits: 0 };
        if (e >= 0) n.digits = m << BigInt(e);
        else { n.digits = m * 5n ** BigInt(-e); n.exp = e; }
        return n;
    }
    /** 값 × 10^frac을 반올림한 정수 (0.5는 0에서 먼 쪽) */
    function scaled(n, frac) {
        const shift = n.exp + frac;
        if (shift >= 0) return n.digits * p10(shift);
        const div = p10(-shift), q = n.digits / div;
        return (n.digits % div) * 2n >= div ? q + 1n : q;
    }
    function splitAt(q, frac) {
        let s = q.toString();
        if (s.length <= frac) s = '0'.repeat(frac + 1 - s.length) + s;
        return [s.slice(0, s.length - frac), s.slice(s.length - frac)];
    }
    function group(digits) {
        if (digits.length <= 3) return digits;
        const first = digits.length % 3;
        let r = first > 0 ? digits.slice(0, first) : '';
        for (let i = first; i < digits.length; i += 3) r += (r.length > 0 ? ',' : '') + digits.slice(i, i + 3);
        return r;
    }
    const signed = (n, rounded, text) => n.neg && rounded !== 0n ? '-' + text : text;
    function fixedPoint(n, frac, grouping) {
        const q = scaled(n, frac);
        let [i, f] = splitAt(q, frac);
        if (grouping) i = group(i);
        return signed(n, q, frac > 0 ? i + '.' + f : i);
    }
    function exponent(n, precision, e) {
        let q, exp;
        if (n.digits === 0n) { q = 0n; exp = 0; }
        else {
            const length = n.digits.toString().length;
            exp = length - 1 + n.exp;
            const shift = length - (precision + 1);
            if (shift > 0) {
                const div = p10(shift);
                q = n.digits / div;
                if ((n.digits % div) * 2n >= div) q += 1n;
            }
            else q = n.digits * p10(-shift);
            if (q >= p10(precision + 1)) { q /= 10n; exp++; }
        }
        const m = q.toString().padStart(precision + 1, '0');
        const text = m.slice(0, 1) + (precision > 0 ? '.' + m.slice(1) : '') + e + (exp < 0 ? '-' : '+') + String(Math.abs(exp)).padStart(3, '0');
        return signed(n, q, text);
    }
    function customFormat(n, pattern) {
        let prefix = '', suffix = '', seen = false, point = false, grouping = false, intZeros = 0, fracZeros = 0, fracHashes = 0;
        const literal = (text) => { if (seen) suffix += text; else prefix += text; };
        for (let i = 0; i < pattern.length; i++) {
            const ch = pattern[i];
            switch (ch) {
                case "'": case '"': {
                    const end = pattern.indexOf(ch, i + 1);
                    if (end < 0) throw badFmt();
                    literal(pattern.slice(i + 1, end));
                    i = end;
                    break;
                }
                case '\\':
                    if (i + 1 >= pattern.length) throw badFmt();
                    literal(pattern[++i]);
                    break;
                case '0': case '#':
                    seen = true;
                    if (point) { if (ch === '0') { fracZeros = fracZeros + fracHashes + 1; fracHashes = 0; } else fracHashes++; }
                    else if (ch === '0') intZeros++;
                    break;
                case '.':
                    if (!point) { point = true; seen = true; }
                    break;
                case ',':
                    if (seen && !point) grouping = true; else literal(',');
                    break;
                case '%':
                    n.exp += 2;
                    literal('%');
                    break;
                default:
                    literal(ch);
            }
        }
        const fracMax = fracZeros + fracHashes;
        const q = scaled(n, fracMax);
        let [ip, fp] = splitAt(q, fracMax);
        let keep = fp.length;
        while (keep > fracZeros && fp[keep - 1] === '0') keep--;
        fp = fp.slice(0, keep);
        ip = ip.replace(/^0+/, '');
        if (ip.length < intZeros) ip = '0'.repeat(intZeros - ip.length) + ip;
        if (grouping) ip = group(ip);
        const text = prefix + (fp.length > 0 ? ip + '.' + fp : ip) + suffix;
        return n.neg && q !== 0n ? '-' + text : text;
    }
    /** 값 하나의 서식 (t는 값의 타입, 비어 있으면 출력과 같은 모양) */
    function formatValue(t, v, spec) {
        if (spec === null || spec === undefined || spec === '') return t.show(v);
        let d = t, x = v;
        if (x instanceof JBox) { d = x.t; x = x.v; }
        if (x instanceof JDate) return formatDate(x, spec);
        const n = numOf(d, x);
        if (n === null) return t.show(v);
        if (n.special) return n.special;
        const kind = spec[0];
        if (!('DdXxFfNnEePpGg'.includes(kind) && spec.length <= 3 && /^[0-9]*$/.test(spec.slice(1))))
            return customFormat(n, spec);
        const precision = spec.length > 1 ? parseInt(spec.slice(1), 10) : null;
        switch (kind) {
            case 'D': case 'd':
                if (!n.integral) throw badFmt();
                return signed(n, n.digits, n.digits.toString().padStart(precision ?? 0, '0'));
            case 'X': case 'x': {
                if (!n.integral) throw badFmt();
                let hex = (n.neg && n.bits > 0 ? (1n << BigInt(n.bits)) - n.digits : n.digits).toString(16);
                if (kind === 'X') hex = hex.toUpperCase();
                hex = hex.padStart(precision ?? 0, '0');
                return n.neg && n.bits === 0 ? '-' + hex : hex;
            }
            case 'F': case 'f': return fixedPoint(n, precision ?? 2, false);
            case 'N': case 'n': return fixedPoint(n, precision ?? 2, true);
            case 'E': case 'e': return exponent(n, precision ?? 6, kind);
            case 'P': case 'p': n.exp += 2; return fixedPoint(n, precision ?? 2, true) + ' %';
            default: return t.show(v);
        }
    }
    /** "{0}, {1:F2}, {2,5}" (args: [타입, 값]의 배열) */
    function textFormat(format, args) {
        if (format === null || format === undefined) throw nullRef();
        const num = (j) => {
            const start = j;
            let v = 0;
            while (j < format.length && format[j] >= '0' && format[j] <= '9' && j - start < 6) v = v * 10 + (format.charCodeAt(j++) - 48);
            return [j === start ? -1 : v, j];
        };
        let sb = '', i = 0;
        while (i < format.length) {
            const ch = format[i];
            if (ch === '}') {
                if (format[i + 1] === '}') { sb += '}'; i += 2; continue; }
                throw badFmt();
            }
            if (ch !== '{') { sb += ch; i++; continue; }
            if (format[i + 1] === '{') { sb += '{'; i += 2; continue; }
            let [index, j] = num(i + 1);
            if (index < 0) throw badFmt();
            let align = 0;
            if (format[j] === ',') {
                j++;
                const left = format[j] === '-';
                if (left) j++;
                let a;
                [a, j] = num(j);
                if (a < 0) throw badFmt();
                align = left ? -a : a;
            }
            let spec = null;
            if (format[j] === ':') {
                const end = format.indexOf('}', j + 1);
                if (end < 0) throw badFmt();
                spec = format.slice(j + 1, end);
                j = end;
            }
            if (j >= format.length || format[j] !== '}') throw badFmt();
            if (index >= args.length) throw err(`서식의 인자 번호 ${index}이(가) 범위를 벗어났습니다.`, 'IndexOutOfRange');
            let text = formatValue(args[index][0], args[index][1], spec);
            const width = Math.abs(align);
            limitLength(sb.length + Math.max(width, text.length));
            if (text.length < width) text = align > 0 ? text.padStart(width) : text.padEnd(width);
            sb += text;
            i = j + 1;
        }
        return sb;
    }

    // ---------- StringBuilder ----------
    class JBuilder extends JVal {
        constructor() { super(); this.s = ''; }
        show() { return this.s; }
    }
    const sbAdd = (sb, s) => { limitLength(nn(sb).s.length + s.length); if (c.maxMemory > 0) charge(2 * s.length); sb.s += s; };
    const StringBuilderLibrary = {
        New_0: () => new JBuilder(),
        Append_2: (t, sb, v) => sbAdd(sb, t.show(v)),
        AppendLine_1: (sb) => sbAdd(sb, '\n'),
        AppendLine_2: (t, sb, v) => sbAdd(sb, t.show(v) + '\n'),
        Insert_3: (t, sb, i, v) => {
            const s = t.show(v);
            if (i < 0 || i > nn(sb).s.length) throw index();
            limitLength(sb.s.length + s.length);
            if (c.maxMemory > 0) charge(2 * s.length);
            sb.s = sb.s.slice(0, i) + s + sb.s.slice(i);
        },
        Remove_3: (sb, start, n) => {
            if (start < 0 || n < 0 || start + n > nn(sb).s.length) throw index();
            sb.s = sb.s.slice(0, start) + sb.s.slice(start + n);
        },
        Clear_1: (sb) => { nn(sb).s = ''; },
        Length_1: (sb) => nn(sb).s.length,
        ToString_1: (sb) => nn(sb).s,
    };

    // ---------- UTF-8, Base64, 해시 ----------
    /** 문자열 → UTF-8 (짝 없는 서로게이트는 U+FFFD, .NET과 같음) */
    function utf8(s) {
        const out = new Uint8Array(s.length * 3);
        let o = 0;
        for (let i = 0; i < s.length; i++) {
            let c = s.charCodeAt(i);
            if (c >= 0xD800 && c <= 0xDFFF) {
                const d = i + 1 < s.length ? s.charCodeAt(i + 1) : 0;
                if (c <= 0xDBFF && d >= 0xDC00 && d <= 0xDFFF) { c = 0x10000 + ((c - 0xD800) << 10) + (d - 0xDC00); i++; }
                else c = 0xFFFD;
            }
            if (c < 0x80) out[o++] = c;
            else if (c < 0x800) { out[o++] = 0xC0 | (c >> 6); out[o++] = 0x80 | (c & 63); }
            else if (c < 0x10000) { out[o++] = 0xE0 | (c >> 12); out[o++] = 0x80 | ((c >> 6) & 63); out[o++] = 0x80 | (c & 63); }
            else { out[o++] = 0xF0 | (c >> 18); out[o++] = 0x80 | ((c >> 12) & 63); out[o++] = 0x80 | ((c >> 6) & 63); out[o++] = 0x80 | (c & 63); }
        }
        return out.subarray(0, o);
    }
    /** UTF-8 → 문자열 (틀린 바이트가 있으면 오류) */
    function utf8Decode(b) {
        const bad = () => err('UTF-8 형식이 올바르지 않습니다.', 'InvalidFormat');
        const units = [], parts = [];
        for (let i = 0; i < b.length;) {
            const x = b[i];
            let cp, need, min;
            if (x < 0x80) { cp = x; need = 0; min = 0; }
            else if (x >= 0xC2 && x <= 0xDF) { cp = x & 0x1F; need = 1; min = 0x80; }
            else if (x >= 0xE0 && x <= 0xEF) { cp = x & 0x0F; need = 2; min = 0x800; }
            else if (x >= 0xF0 && x <= 0xF4) { cp = x & 0x07; need = 3; min = 0x10000; }
            else throw bad();
            if (need > 0 && i + need >= b.length) throw bad();
            for (let k = 1; k <= need; k++) {
                const y = b[i + k];
                if ((y & 0xC0) !== 0x80) throw bad();
                cp = (cp << 6) | (y & 63);
            }
            if (cp < min || cp > 0x10FFFF || (cp >= 0xD800 && cp <= 0xDFFF)) throw bad();
            if (cp >= 0x10000) { cp -= 0x10000; units.push(0xD800 + (cp >> 10), 0xDC00 + (cp & 1023)); }
            else units.push(cp);
            i += need + 1;
            if (units.length >= 8192) { parts.push(String.fromCharCode.apply(null, units)); units.length = 0; }
        }
        parts.push(String.fromCharCode.apply(null, units));
        return parts.join('');
    }
    const B64 = 'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/';
    const B64I = new Int16Array(128).fill(-1);
    for (let i = 0; i < 64; i++) B64I[B64.charCodeAt(i)] = i;
    const Base64Library = {
        Encode_1: (text) => {
            const b = utf8(str(text));
            limitLength(Math.floor((b.length + 2) / 3) * 4);
            const parts = [];
            for (let i = 0; i < b.length; i += 3) {
                const n = (b[i] << 16) | ((i + 1 < b.length ? b[i + 1] : 0) << 8) | (i + 2 < b.length ? b[i + 2] : 0);
                parts.push(B64[n >> 18] + B64[(n >> 12) & 63] + (i + 1 < b.length ? B64[(n >> 6) & 63] : '=') + (i + 2 < b.length ? B64[n & 63] : '='));
            }
            return parts.join('');
        },
        Decode_1: (text) => {
            const s = str(text), bad = () => err('Base64 형식이 올바르지 않습니다.', 'InvalidFormat');
            if (s.length % 4 !== 0) throw bad();
            const pad = s.endsWith('==') ? 2 : s.endsWith('=') ? 1 : 0;
            const out = new Uint8Array(s.length / 4 * 3 - pad);
            let o = 0;
            for (let i = 0; i < s.length; i += 4) {
                let n = 0;
                for (let k = 0; k < 4; k++) {
                    let v = 0;
                    if (i + k < s.length - pad) {
                        const code = s.charCodeAt(i + k);
                        v = code < 128 ? B64I[code] : -1;
                        if (v < 0) throw bad();
                    }
                    n = n * 64 + v;
                }
                const last = i + 4 >= s.length;
                if (last && (pad === 2 ? (n & 0xFFFF) !== 0 : pad === 1 ? (n & 0xFF) !== 0 : false)) throw bad();
                out[o++] = n >> 16;
                if (o < out.length) out[o++] = (n >> 8) & 255;
                if (o < out.length) out[o++] = n & 255;
            }
            return utf8Decode(out);
        },
    };
    const SHA_K = new Uint32Array([
        0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5,
        0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174,
        0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da,
        0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
        0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85,
        0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
        0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3,
        0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2,
    ]);
    function sha256(bytes) {
        const n = bytes.length, total = Math.ceil((n + 9) / 64) * 64;
        const m = new Uint8Array(total);
        m.set(bytes);
        m[n] = 0x80;
        const dv = new DataView(m.buffer);
        dv.setUint32(total - 8, Math.floor(n / 0x20000000));
        dv.setUint32(total - 4, (n * 8) >>> 0);
        const h = new Uint32Array([0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a, 0x510e527f, 0x9b05688c, 0x1f83d9ab, 0x5be0cd19]);
        const w = new Uint32Array(64);
        for (let off = 0; off < total; off += 64) {
            for (let i = 0; i < 16; i++) w[i] = dv.getUint32(off + i * 4);
            for (let i = 16; i < 64; i++) {
                const a = w[i - 15], b = w[i - 2];
                const s0 = ((a >>> 7) | (a << 25)) ^ ((a >>> 18) | (a << 14)) ^ (a >>> 3);
                const s1 = ((b >>> 17) | (b << 15)) ^ ((b >>> 19) | (b << 13)) ^ (b >>> 10);
                w[i] = w[i - 16] + s0 + w[i - 7] + s1;
            }
            let a = h[0], b = h[1], c = h[2], d = h[3], e = h[4], f = h[5], g = h[6], k = h[7];
            for (let i = 0; i < 64; i++) {
                const S1 = ((e >>> 6) | (e << 26)) ^ ((e >>> 11) | (e << 21)) ^ ((e >>> 25) | (e << 7));
                const t1 = (k + S1 + ((e & f) ^ (~e & g)) + SHA_K[i] + w[i]) | 0;
                const S0 = ((a >>> 2) | (a << 30)) ^ ((a >>> 13) | (a << 19)) ^ ((a >>> 22) | (a << 10));
                const t2 = (S0 + ((a & b) ^ (a & c) ^ (b & c))) | 0;
                k = g; g = f; f = e; e = (d + t1) | 0; d = c; c = b; b = a; a = (t1 + t2) | 0;
            }
            h[0] += a; h[1] += b; h[2] += c; h[3] += d; h[4] += e; h[5] += f; h[6] += g; h[7] += k;
        }
        return Array.from(h, (x) => x.toString(16).padStart(8, '0')).join('');
    }
    let crcTable = null;
    function crc32(bytes) {
        if (crcTable === null) {
            crcTable = new Uint32Array(256);
            for (let i = 0; i < 256; i++) {
                let x = i;
                for (let k = 0; k < 8; k++) x = x & 1 ? 0xEDB88320 ^ (x >>> 1) : x >>> 1;
                crcTable[i] = x;
            }
        }
        let crc = 0xFFFFFFFF;
        for (let i = 0; i < bytes.length; i++) crc = crcTable[(crc ^ bytes[i]) & 0xFF] ^ (crc >>> 8);
        return (crc ^ 0xFFFFFFFF) >>> 0;
    }
    const HashLibrary = {
        Sha256_1: (text) => sha256(utf8(str(text))),
        Crc32_1: (text) => crc32(utf8(str(text))),
    };
    const GuidLibrary = {
        New_0: () => {
            const g = typeof crypto !== 'undefined' ? crypto : null;
            if (g && typeof g.randomUUID === 'function') return g.randomUUID();
            const b = new Uint8Array(16);
            if (g && g.getRandomValues) g.getRandomValues(b);
            else for (let i = 0; i < 16; i++) b[i] = Math.floor(Math.random() * 256);
            b[6] = (b[6] & 0x0F) | 0x40;
            b[8] = (b[8] & 0x3F) | 0x80;
            const h = Array.from(b, (x) => x.toString(16).padStart(2, '0')).join('');
            return h.slice(0, 8) + '-' + h.slice(8, 12) + '-' + h.slice(12, 16) + '-' + h.slice(16, 20) + '-' + h.slice(20);
        },
    };

    // ---------- 시드를 정한 난수 (xoshiro128**, .NET의 SeededRandom과 같은 수열) ----------
    const fmix32 = (z) => {
        z ^= z >>> 16; z = Math.imul(z, 0x85EBCA6B);
        z ^= z >>> 13; z = Math.imul(z, 0xC2B2AE35);
        z ^= z >>> 16;
        return z >>> 0;
    };
    class JRng extends JVal {
        constructor(seed) {
            super();
            const s = seed >>> 0;
            this.a = fmix32((s + Math.imul(1, 0x9E3779B9)) >>> 0) | 0;
            this.b = fmix32((s + Math.imul(2, 0x9E3779B9)) >>> 0) | 0;
            this.c = fmix32((s + Math.imul(3, 0x9E3779B9)) >>> 0) | 0;
            this.d = fmix32((s + Math.imul(4, 0x9E3779B9)) >>> 0) | 0;
            if ((this.a | this.b | this.c | this.d) === 0) this.a = 1;
        }
        next32() {
            const r5 = Math.imul(this.b, 5);
            const result = Math.imul((r5 << 7) | (r5 >>> 25), 9) >>> 0;
            const t = this.b << 9;
            this.c ^= this.a; this.d ^= this.b; this.b ^= this.c; this.a ^= this.d; this.c ^= t;
            this.d = (this.d << 11) | (this.d >>> 21);
            return result;
        }
        below(range) {
            const threshold = (4294967296 - range) % range;
            for (;;) {
                const x = this.next32();
                if (x >= threshold) return x % range;
            }
        }
        next(max) {
            if (max < 0) throw index();
            return max === 0 ? 0 : this.below(max);
        }
        range(min, max) {
            if (min > max) throw index();
            return max === min ? min : min + this.below(max - min);
        }
        nextDouble() {
            const hi = this.next32() >>> 5, lo = this.next32() >>> 6;
            return (hi * 67108864 + lo) / 9007199254740992;
        }
        show() { return 'Random'; }
    }
    const SeededRandomLibrary = {
        New_1: (seed) => new JRng(seed),
        Next_1: (r) => nn(r).next(2147483647),
        Next_2: (r, max) => nn(r).next(max),
        Next_3: (r, min, max) => nn(r).range(min, max),
        NextDouble_1: (r) => nn(r).nextDouble(),
    };
    function shuffle(l, next) {
        list(l);
        for (let i = l.length - 1; i > 0; i--) {
            const j = next(i + 1), x = l[i];
            l[i] = l[j];
            l[j] = x;
        }
    }
    const ShuffleLibrary = {
        Shuffle_1: (t, l) => shuffle(l, (n) => Math.floor(random() * n)),
    };

    // ---------- Math 보강 ----------
    /** 세제곱근 (FreeBSD의 cbrt, .NET 쪽과 같은 계산) */
    function cbrt(x) {
        const B1 = 715094163, B2 = 696219795;
        const P0 = 1.87595182427177009643, P1 = -1.88497979543377169875, P2 = 1.621429720105354466140,
            P3 = -0.758397934778766047437, P4 = 0.145996192886612446982;
        f64v.setFloat64(0, x);
        let hx = f64v.getUint32(0);
        const low = f64v.getUint32(4), sign = (hx & 0x80000000) >>> 0;
        hx = (hx ^ sign) >>> 0;
        if (hx >= 0x7ff00000) return x + x;
        let t;
        if (hx < 0x00100000) {
            if ((hx | low) === 0) return x;
            f64v.setFloat64(0, 18014398509481984 * x);
            const high = f64v.getUint32(0);
            f64v.setUint32(0, (sign | (Math.floor((high & 0x7fffffff) / 3) + B2)) >>> 0);
        }
        else f64v.setUint32(0, (sign | (Math.floor(hx / 3) + B1)) >>> 0);
        f64v.setUint32(4, 0);
        t = f64v.getFloat64(0);
        let r = (t * t) * (t / x);
        t = t * ((P0 + r * (P1 + r * P2)) + ((r * r) * r) * (P3 + r * P4));
        f64v.setFloat64(0, t);
        let hi = f64v.getUint32(0), lo = f64v.getUint32(4) + 0x80000000;
        if (lo >= 0x100000000) { lo -= 0x100000000; hi = (hi + 1) >>> 0; }
        f64v.setUint32(0, hi);
        f64v.setUint32(4, (lo & 0xc0000000) >>> 0);
        t = f64v.getFloat64(0);
        const s = t * t;
        r = x / s;
        const w = t + t;
        r = (r - t) / (w + r);
        return t + t * r;
    }
    function gcdBig(a, b) {
        if (a < 0n) a = -a;
        if (b < 0n) b = -b;
        while (b !== 0n) [a, b] = [b, a % b];
        return a;
    }

    // ---------- Convert 보강 ----------
    const checkRadix = (radix) => { if (radix < 2 || radix > 36) throw err('진법은 2부터 36까지입니다.', 'InvalidArgument'); };
    function parseRadix(s, radix) {
        checkRadix(radix);
        const t = trimEnd(trimStart(str(s)));
        let i = 0, neg = false;
        if (t.length > 0 && (t[0] === '+' || t[0] === '-')) { neg = t[0] === '-'; i = 1; }
        if (i >= t.length) throw format();
        const limit = neg ? 9223372036854775808n : I64_MAX, R = BigInt(radix);
        let v = 0n, over = false;
        for (; i < t.length; i++) {
            const code = t.charCodeAt(i);
            const d = code >= 48 && code <= 57 ? code - 48 : code >= 97 && code <= 122 ? code - 87 : code >= 65 && code <= 90 ? code - 55 : 99;
            if (d >= radix) throw format();
            if (!over) { v = v * R + BigInt(d); if (v > limit) over = true; }
        }
        if (over) throw overflow();
        return lnorm(neg ? -v : v);
    }
    function tryParse(f) {
        try { return f(); }
        catch (e) {
            if (e instanceof JyunoFailure && e.kind === 'error') return null;
            throw e;
        }
    }

    // ---------- F#의 Array 모듈 (Library/ArrayModule.cs와 같은 규칙, 순서, 메시지) ----------
    const emptyArray = () => err('빈 배열입니다.', 'EmptyCollection');
    const notFound = () => err('조건에 맞는 원소가 없습니다.', 'NotFound');
    const negativeCount = () => err('개수는 0 이상이어야 합니다.', 'InvalidArgument');
    function sameLength(a, b) { if (a !== b) throw err('배열의 길이가 다릅니다.', 'InvalidArgument'); }
    function alloc(t, n, v) {
        if (n < 0) throw negativeCount();
        limitCount(n);
        return newList(t, new Array(n).fill(v));
    }
    function findIndex(a, f, back) {
        list(a);
        if (back) { for (let i = a.length - 1; i >= 0; i--) if (f(a[i])) return i; }
        else { for (let i = 0; i < a.length; i++) if (f(a[i])) return i; }
        return -1;
    }
    function bestOf(k, a, key, sign) {
        if (list(a).length === 0) throw emptyArray();
        let result = a[0], rk = key(result);
        for (let i = 1; i < a.length; i++) {
            const ki = key(a[i]);
            if (Math.sign(k.cmp(ki, rk)) === sign) { result = a[i]; rk = ki; }
        }
        return result;
    }
    function insertMany(t, a, i, vs) {
        const n = list(a).length;
        if (i < 0 || i > n) throw index();
        limitCount(n + list(vs).length);
        return newList(t, a.slice(0, i).concat(vs, a.slice(i)));
    }
    function removeMany(t, a, i, n) {
        if (i < 0 || n < 0 || i > list(a).length - n) throw index();
        return newList(t, a.slice(0, i).concat(a.slice(i + n)));
    }
    /** Tuple (.NET의 ValueTuple, 값으로 비교) */
    class JTuple extends JVal {
        constructor(t, i) { super(); this.t = t; this.i = i; }
        show() { let s = '('; for (let k = 0; k < this.i.length; k++) s = shown(s + (k > 0 ? ', ' : '') + this.t[k].show(this.i[k])); return shown(s + ')'); }
        equals(o) {
            if (!(o instanceof JTuple) || o.i.length !== this.i.length) return false;
            for (let k = 0; k < this.i.length; k++) if (!this.t[k].eq(this.i[k], o.i[k])) return false;
            return true;
        }
        compare(o) {
            for (let k = 0; k < this.i.length; k++) { const c = this.t[k].cmp(this.i[k], o.i[k]); if (c !== 0) return c < 0 ? -1 : 1; }
            return 0;
        }
        key() { let s = '('; for (const x of this.i) s += encKey(x) + ','; return s + ')'; }
    }
    const tup = (t, ...i) => new JTuple(t, i);
    // 난수 (next n은 0 이상 n 미만)
    const byRandom = (rf) => (n) => {
        const r = rf();
        if (!(r >= 0 && r < 1)) throw err('난수 함수는 0 이상 1 미만의 값을 돌려줘야 합니다.', 'InvalidArgument');
        return Math.floor(r * n);
    };
    const withRandom = (r) => { nn(r); return (n) => r.next(n); };
    const unseeded = (n) => Math.floor(random() * n);
    function randomChoice(a, next) { if (list(a).length === 0) throw emptyArray(); return a[next(a.length)]; }
    function randomChoices(t, a, n, next) {
        if (n < 0) throw negativeCount();
        if (list(a).length === 0 && n > 0) throw emptyArray();
        limitCount(n);
        const r = new Array(n);
        for (let i = 0; i < n; i++) r[i] = a[next(a.length)];
        return newList(t, r);
    }
    function randomSample(t, a, n, next) {
        if (n < 0) throw negativeCount();
        if (n > list(a).length) throw err('개수가 배열의 길이보다 큽니다.', 'InvalidArgument');
        const pool = a.slice();
        for (let i = 0; i < n; i++) {
            const j = i + next(pool.length - i), x = pool[i];
            pool[i] = pool[j];
            pool[j] = x;
        }
        return newList(t, pool.slice(0, n));
    }
    function randomShuffled(t, a, next) { const r = list(a).slice(); shuffle(r, next); return newList(t, r); }
    // T?를 돌려주는 함수 (값 타입 쪽 ArrayLibrary, 참조 타입 쪽 ArrayRefLibrary가 같음)
    const ArrayOptions = {
        TryItem_2: (t, a, i) => i >= 0 && i < list(a).length ? a[i] : null,
        TryHead_1: (t, a) => list(a).length > 0 ? a[0] : null,
        TryLast_1: (t, a) => list(a).length > 0 ? a[a.length - 1] : null,
        TryExactlyOne_1: (t, a) => list(a).length === 1 ? a[0] : null,
        TryFind_2: (t, a, f) => { const i = findIndex(a, f, false); return i >= 0 ? a[i] : null; },
        TryFindBack_2: (t, a, f) => { const i = findIndex(a, f, true); return i >= 0 ? a[i] : null; },
        Choose_2: (t, u, a, f) => { const r = []; for (const x of list(a)) { const v = f(x); if (v !== null) r.push(v); } return newList(u, r); },
        Pick_2: (t, u, a, f) => { for (const x of list(a)) { const v = f(x); if (v !== null) return v; } throw notFound(); },
        TryPick_2: (t, u, a, f) => { for (const x of list(a)) { const v = f(x); if (v !== null) return v; } return null; },
    };
    const ArrayModule = {
        Create_2: (t, n, v) => alloc(t, n, v),
        Replicate_2: (t, n, v) => alloc(t, n, v),
        ZeroCreate_1: (t, n) => alloc(t, n, t.def),
        Init_2: (t, n, f) => { const r = alloc(t, n, t.def); for (let i = 0; i < r.length; i++) r[i] = f(i); return r; },
        Empty_0: (t) => newList(t, []),
        Singleton_1: (t, v) => newList(t, [v]),
        OfList_1: (t, l) => newList(t, list(l).slice()),
        Unfold_2: (t, s, state, g) => {
            const r = newList(t, []);
            for (;;) {
                const next = g(state);
                if (next === null) return r;
                limitCount(r.length + 1);
                r.push(next.i[0]);
                state = next.i[1];
            }
        },
        Length_1: (t, a) => list(a).length,
        IsEmpty_1: (t, a) => list(a).length === 0,
        Get_2: (t, a, i) => at(a, i),
        Item_2: (t, a, i) => at(a, i),
        Set_3: (t, a, i, v) => set(a, i, v),
        Head_1: (t, a) => { if (list(a).length === 0) throw emptyArray(); return a[0]; },
        Last_1: (t, a) => { if (list(a).length === 0) throw emptyArray(); return a[a.length - 1]; },
        ExactlyOne_1: (t, a) => { if (list(a).length !== 1) throw err('배열의 원소가 하나가 아닙니다.', 'InvalidArgument'); return a[0]; },
        ...ArrayOptions,
        Tail_1: (t, a) => { if (list(a).length === 0) throw emptyArray(); return newList(t, a.slice(1)); },
        Append_2: (t, a, b) => { limitCount(list(a).length + list(b).length); return newList(t, a.concat(b)); },
        Concat_1: (t, arrays) => {
            let n = 0;
            for (const a of list(arrays)) n += list(a).length;
            limitCount(n);
            const r = [];
            for (const a of arrays) for (let i = 0; i < a.length; i++) r.push(a[i]);
            return newList(t, r);
        },
        Sub_3: (t, a, start, n) => { if (start < 0 || n < 0 || start > list(a).length - n) throw index(); return newList(t, a.slice(start, start + n)); },
        Blit_5: (t, src, si, dst, di, n) => {
            if (si < 0 || di < 0 || n < 0 || si > list(src).length - n || di > list(dst).length - n) throw index();
            const part = src.slice(si, si + n);
            for (let k = 0; k < n; k++) dst[di + k] = part[k];
        },
        Fill_4: (t, a, start, n, v) => { if (start < 0 || n < 0 || start > list(a).length - n) throw index(); a.fill(v, start, start + n); },
        Rev_1: (t, a) => newList(t, list(a).slice().reverse()),
        Take_2: (t, a, n) => { if (n < 0) throw negativeCount(); if (n > list(a).length) throw index(); return newList(t, a.slice(0, n)); },
        Skip_2: (t, a, n) => { if (n > list(a).length) throw index(); return newList(t, a.slice(Math.max(n, 0))); },
        Truncate_2: (t, a, n) => newList(t, list(a).slice(0, Math.min(Math.max(n, 0), a.length))),
        TakeWhile_2: (t, a, f) => { let i = 0; while (i < list(a).length && f(a[i])) i++; return newList(t, a.slice(0, i)); },
        SkipWhile_2: (t, a, f) => { let i = 0; while (i < list(a).length && f(a[i])) i++; return newList(t, a.slice(i)); },
        SplitAt_2: (t, a, i) => {
            if (i < 0) throw negativeCount();
            if (i > list(a).length) throw index();
            return tup([T.ref, T.ref], newList(t, a.slice(0, i)), newList(t, a.slice(i)));
        },
        ChunkBySize_2: (t, a, size) => {
            if (size <= 0) throw err('크기는 1 이상이어야 합니다.', 'InvalidArgument');
            const r = [];
            for (let i = 0; i < list(a).length; i += size) r.push(newList(t, a.slice(i, i + size)));
            return r;
        },
        SplitInto_2: (t, a, count) => {
            if (count <= 0) throw err('개수는 1 이상이어야 합니다.', 'InvalidArgument');
            const n = list(a).length, parts = Math.min(count, n), r = [];
            if (parts === 0) return r;
            const size = Math.floor(n / parts), extra = n % parts;
            let k = 0;
            for (let i = 0; i < parts; i++) {
                const len = size + (i < extra ? 1 : 0);
                r.push(newList(t, a.slice(k, k + len)));
                k += len;
            }
            return r;
        },
        Windowed_2: (t, a, size) => {
            if (size <= 0) throw err('크기는 1 이상이어야 합니다.', 'InvalidArgument');
            const n = list(a).length;
            if (size > n) return [];
            limitCount((n - size + 1) * size);
            const r = [];
            for (let i = 0; i + size <= n; i++) r.push(newList(t, a.slice(i, i + size)));
            return r;
        },
        InsertAt_3: (t, a, i, v) => insertMany(t, a, i, [v]),
        InsertManyAt_3: (t, a, i, vs) => insertMany(t, a, i, vs),
        RemoveAt_2: (t, a, i) => { const n = list(a).length; if (i < 0 || i >= n) throw index(); return removeMany(t, a, i, 1); },
        RemoveManyAt_3: (t, a, i, n) => removeMany(t, a, i, n),
        UpdateAt_3: (t, a, i, v) => { const n = list(a).length; if (i < 0 || i >= n) throw index(); const r = newList(t, a.slice()); r[i] = v; return r; },
        Map_2: (t, u, a, f) => { const r = new Array(list(a).length); for (let i = 0; i < r.length; i++) r[i] = f(a[i]); return newList(u, r); },
        Mapi_2: (t, u, a, f) => { const r = new Array(list(a).length); for (let i = 0; i < r.length; i++) r[i] = f(i, a[i]); return newList(u, r); },
        Map2_3: (t1, t2, u, a, b, f) => {
            sameLength(list(a).length, list(b).length);
            const r = new Array(a.length);
            for (let i = 0; i < r.length; i++) r[i] = f(a[i], b[i]);
            return newList(u, r);
        },
        Mapi2_3: (t1, t2, u, a, b, f) => {
            sameLength(list(a).length, list(b).length);
            const r = new Array(a.length);
            for (let i = 0; i < r.length; i++) r[i] = f(i, a[i], b[i]);
            return newList(u, r);
        },
        Map3_4: (t1, t2, t3, u, a, b, c, f) => {
            sameLength(list(a).length, list(b).length);
            sameLength(a.length, list(c).length);
            const r = new Array(a.length);
            for (let i = 0; i < r.length; i++) r[i] = f(a[i], b[i], c[i]);
            return newList(u, r);
        },
        Collect_2: (t, u, a, f) => {
            const r = [];
            for (const x of list(a)) {
                const part = list(f(x));
                limitCount(r.length + part.length);
                for (let i = 0; i < part.length; i++) r.push(part[i]);
            }
            return newList(u, r);
        },
        Indexed_1: (t, a) => list(a).map((x, i) => tup([T.i32, t], i, x)),
        Permute_2: (t, a, f) => {
            const n = list(a).length, r = new Array(n), seen = new Array(n).fill(false);
            for (let i = 0; i < n; i++) {
                const j = f(i);
                if (j < 0 || j >= n || seen[j]) throw err('순열이 아닙니다.', 'InvalidArgument');
                seen[j] = true;
                r[j] = a[i];
            }
            return newList(t, r);
        },
        MapFold_3: (t, s, u, a, state, f) => {
            const r = new Array(list(a).length);
            for (let i = 0; i < r.length; i++) { const p = f(state, a[i]); r[i] = p.i[0]; state = p.i[1]; }
            return tup([T.ref, s], newList(u, r), state);
        },
        MapFoldBack_3: (t, s, u, a, state, f) => {
            const r = new Array(list(a).length);
            for (let i = r.length - 1; i >= 0; i--) { const p = f(a[i], state); r[i] = p.i[0]; state = p.i[1]; }
            return tup([T.ref, s], newList(u, r), state);
        },
        Iter_2: (t, a, f) => { for (let i = 0; i < list(a).length; i++) f(a[i]); },
        Iteri_2: (t, a, f) => { for (let i = 0; i < list(a).length; i++) f(i, a[i]); },
        Iter2_3: (t1, t2, a, b, f) => { sameLength(list(a).length, list(b).length); for (let i = 0; i < a.length; i++) f(a[i], b[i]); },
        Iteri2_3: (t1, t2, a, b, f) => { sameLength(list(a).length, list(b).length); for (let i = 0; i < a.length; i++) f(i, a[i], b[i]); },
        Filter_2: (t, a, f) => { const r = []; for (const x of list(a)) if (f(x)) r.push(x); return newList(t, r); },
        Where_2: (t, a, f) => { const r = []; for (const x of list(a)) if (f(x)) r.push(x); return newList(t, r); },
        Partition_2: (t, a, f) => {
            const yes = [], no = [];
            for (const x of list(a)) (f(x) ? yes : no).push(x);
            return tup([T.ref, T.ref], newList(t, yes), newList(t, no));
        },
        Distinct_1: (t, a) => { const seen = new Slots(), r = []; for (const x of list(a)) if (seen.index(x) < 0) { seen.add(x, true); r.push(x); } return newList(t, r); },
        DistinctBy_2: (t, k, a, f) => {
            const seen = new Slots(), r = [];
            for (const x of list(a)) { const key = f(x); if (seen.index(key) < 0) { seen.add(key, true); r.push(x); } }
            return newList(t, r);
        },
        Except_2: (t, a, items) => {
            const seen = new Slots(), r = [];
            for (const x of list(items)) if (seen.index(x) < 0) seen.add(x, true);
            for (const x of list(a)) if (seen.index(x) < 0) { seen.add(x, true); r.push(x); }
            return newList(t, r);
        },
        Exists_2: (t, a, f) => { for (const x of list(a)) if (f(x)) return true; return false; },
        Exists2_3: (t1, t2, a, b, f) => { sameLength(list(a).length, list(b).length); for (let i = 0; i < a.length; i++) if (f(a[i], b[i])) return true; return false; },
        ForAll_2: (t, a, f) => { for (const x of list(a)) if (!f(x)) return false; return true; },
        ForAll2_3: (t1, t2, a, b, f) => { sameLength(list(a).length, list(b).length); for (let i = 0; i < a.length; i++) if (!f(a[i], b[i])) return false; return true; },
        Find_2: (t, a, f) => { const i = findIndex(a, f, false); if (i < 0) throw notFound(); return a[i]; },
        FindBack_2: (t, a, f) => { const i = findIndex(a, f, true); if (i < 0) throw notFound(); return a[i]; },
        FindIndex_2: (t, a, f) => { const i = findIndex(a, f, false); if (i < 0) throw notFound(); return i; },
        FindIndexBack_2: (t, a, f) => { const i = findIndex(a, f, true); if (i < 0) throw notFound(); return i; },
        TryFindIndex_2: (t, a, f) => { const i = findIndex(a, f, false); return i >= 0 ? i : null; },
        TryFindIndexBack_2: (t, a, f) => { const i = findIndex(a, f, true); return i >= 0 ? i : null; },
        Fold_3: (t, s, a, state, f) => { for (const x of list(a)) state = f(state, x); return state; },
        FoldBack_3: (t, s, a, state, f) => { for (let i = list(a).length - 1; i >= 0; i--) state = f(a[i], state); return state; },
        Fold2_4: (t1, t2, s, a, b, state, f) => { sameLength(list(a).length, list(b).length); for (let i = 0; i < a.length; i++) state = f(state, a[i], b[i]); return state; },
        FoldBack2_4: (t1, t2, s, a, b, state, f) => { sameLength(list(a).length, list(b).length); for (let i = a.length - 1; i >= 0; i--) state = f(a[i], b[i], state); return state; },
        Reduce_2: (t, a, f) => { if (list(a).length === 0) throw emptyArray(); let acc = a[0]; for (let i = 1; i < a.length; i++) acc = f(acc, a[i]); return acc; },
        ReduceBack_2: (t, a, f) => { if (list(a).length === 0) throw emptyArray(); let acc = a[a.length - 1]; for (let i = a.length - 2; i >= 0; i--) acc = f(a[i], acc); return acc; },
        Scan_3: (t, s, a, state, f) => {
            const r = alloc(s, list(a).length + 1, s.def);
            r[0] = state;
            for (let i = 0; i < a.length; i++) r[i + 1] = state = f(state, a[i]);
            return r;
        },
        ScanBack_3: (t, s, a, state, f) => {
            const r = alloc(s, list(a).length + 1, s.def);
            r[r.length - 1] = state;
            for (let i = a.length - 1; i >= 0; i--) r[i] = state = f(a[i], state);
            return r;
        },
        Sum_1: (t, a) => { let acc = t.from(0); for (const x of list(a)) acc = t.add(acc, x); return acc; },
        SumBy_2: (t, u, a, f) => { let acc = u.from(0); for (const x of list(a)) acc = u.add(acc, f(x)); return acc; },
        Average_1: (t, a) => { if (list(a).length === 0) throw emptyArray(); let sum = 0; for (const x of a) sum += Number(x); return sum / a.length; },
        AverageBy_2: (t, u, a, f) => { if (list(a).length === 0) throw emptyArray(); let sum = 0; for (const x of a) sum += Number(f(x)); return sum / a.length; },
        Max_1: (t, a) => bestOf(t, a, (x) => x, 1),
        Min_1: (t, a) => bestOf(t, a, (x) => x, -1),
        MaxBy_2: (t, k, a, f) => bestOf(k, a, f, 1),
        MinBy_2: (t, k, a, f) => bestOf(k, a, f, -1),
        CountBy_2: (t, k, a, f) => {
            const index = new Slots(), keys = [], counts = [];
            for (const x of list(a)) {
                const key = nk(f(x)), i = index.index(key);
                if (i < 0) { index.add(key, keys.length); keys.push(key); counts.push(1); }
                else counts[index.v[i]]++;
            }
            return keys.map((key, i) => tup([k, T.i32], key, counts[i]));
        },
        GroupBy_2: (t, k, a, f) => {
            const index = new Slots(), keys = [], groups = [];
            for (const x of list(a)) {
                const key = nk(f(x)), i = index.index(key);
                if (i < 0) { index.add(key, keys.length); keys.push(key); groups.push([x]); }
                else groups[index.v[i]].push(x);
            }
            return keys.map((key, i) => tup([k, T.ref], key, newList(t, groups[i])));
        },
        CompareWith_3: (t, a, b, f) => {
            const n = Math.min(list(a).length, list(b).length);
            for (let i = 0; i < n; i++) { const c = f(a[i], b[i]); if (c !== 0) return c; }
            return a.length < b.length ? -1 : a.length > b.length ? 1 : 0;
        },
        Zip_2: (t1, t2, a, b) => { sameLength(list(a).length, list(b).length); return a.map((x, i) => tup([t1, t2], x, b[i])); },
        Zip3_3: (t1, t2, t3, a, b, c) => {
            sameLength(list(a).length, list(b).length);
            sameLength(a.length, list(c).length);
            return a.map((x, i) => tup([t1, t2, t3], x, b[i], c[i]));
        },
        Unzip_1: (t1, t2, ps) => {
            const a = [], b = [];
            for (const p of list(ps)) { a.push(p.i[0]); b.push(p.i[1]); }
            return tup([T.ref, T.ref], newList(t1, a), newList(t2, b));
        },
        Unzip3_1: (t1, t2, t3, ps) => {
            const a = [], b = [], c = [];
            for (const p of list(ps)) { a.push(p.i[0]); b.push(p.i[1]); c.push(p.i[2]); }
            return tup([T.ref, T.ref, T.ref], newList(t1, a), newList(t2, b), newList(t3, c));
        },
        Pairwise_1: (t, a) => { const r = []; for (let i = 0; i + 1 < list(a).length; i++) r.push(tup([t, t], a[i], a[i + 1])); return r; },
        AllPairs_2: (t1, t2, a, b) => {
            limitCount(list(a).length * list(b).length);
            const r = [];
            for (const x of a) for (const y of b) r.push(tup([t1, t2], x, y));
            return r;
        },
        Transpose_1: (t, arrays) => {
            if (list(arrays).length === 0) return [];
            const n = list(arrays[0]).length;
            for (const a of arrays) sameLength(list(a).length, n);
            const r = [];
            for (let j = 0; j < n; j++) {
                const row = new Array(arrays.length);
                for (let i = 0; i < arrays.length; i++) row[i] = arrays[i][j];
                r.push(newList(t, row));
            }
            return r;
        },
        SortInPlace_1: (t, a) => sortInPlace(list(a), t.cmp),
        SortInPlaceBy_2: (t, k, a, f) => { const r = sortedBy(t, k, list(a), f, false); for (let i = 0; i < r.length; i++) a[i] = r[i]; },
        SortInPlaceWith_2: (t, a, f) => mergeSortInPlace(list(a), byFunction(f)),
        SortBy_2: (t, k, a, f) => sortedBy(t, k, list(a), f, false),
        SortByDescending_2: (t, k, a, f) => sortedBy(t, k, list(a), f, true),
        SortDescending_1: (t, a) => sortedBy(t, t, list(a), (x) => x, true),
        SortWith_2: (t, a, f) => newList(t, mergeSort(list(a), byFunction(f))),
        RandomChoiceBy_2: (t, a, rf) => randomChoice(a, byRandom(rf)),
        RandomChoiceWith_2: (t, a, r) => randomChoice(a, withRandom(r)),
        RandomChoicesBy_3: (t, a, n, rf) => randomChoices(t, a, n, byRandom(rf)),
        RandomChoicesWith_3: (t, a, n, r) => randomChoices(t, a, n, withRandom(r)),
        RandomSampleBy_3: (t, a, n, rf) => randomSample(t, a, n, byRandom(rf)),
        RandomSampleWith_3: (t, a, n, r) => randomSample(t, a, n, withRandom(r)),
        RandomShuffleBy_2: (t, a, rf) => randomShuffled(t, a, byRandom(rf)),
        RandomShuffleWith_2: (t, a, r) => randomShuffled(t, a, withRandom(r)),
        RandomShuffleInPlaceBy_2: (t, a, rf) => shuffle(list(a), byRandom(rf)),
        RandomShuffleInPlaceWith_2: (t, a, r) => shuffle(list(a), withRandom(r)),
    };
    const ArrayRandomLibrary = {
        RandomChoice_1: (t, a) => randomChoice(a, unseeded),
        RandomChoices_2: (t, a, n) => randomChoices(t, a, n, unseeded),
        RandomSample_2: (t, a, n) => randomSample(t, a, n, unseeded),
        RandomShuffle_1: (t, a) => randomShuffled(t, a, unseeded),
        RandomShuffleInPlace_1: (t, a) => shuffle(list(a), unseeded),
    };
    // 문법이 부르는 함수 (Library/Ranges.cs의 RangeLibrary): xs[a..b], xs[^k], [a, ...xs]
    function sliceRange(n, start, startFromEnd, end, endFromEnd) {
        const s = startFromEnd ? n - start : start, e = endFromEnd ? n - end : end;
        if (s < 0 || e > n || s > e) throw index();
        return [s, e];
    }
    function fromEndIndex(n, k) { const i = n - k; if (i < 0 || i >= n) throw index(); return i; }
    function spread(t, parts) {
        let n = 0;
        for (const p of parts) { if (p === null || p === undefined) throw nullRef(); n += p.length; }
        limitCount(n);
        const r = [];
        for (const p of parts) for (let i = 0; i < p.length; i++) r.push(p[i]);
        return newList(t, r);
    }
    const RangeLibrary = {
        // Slice<T>(T[] 또는 List<T>, ...)는 타입을 먼저 받음, Slice(string, ...)는 받지 않음
        Slice_5: (...a) => {
            if (a.length === 6) {
                const [t, xs, s, sf, e, ef] = a;
                const [b, end] = sliceRange(list(xs).length, s, sf, e, ef);
                return newList(t, xs.slice(b, end));
            }
            const [str, s, sf, e, ef] = a;
            const [b, end] = sliceRange(nn(str).length, s, sf, e, ef);
            return str.substring(b, end);
        },
        FromEnd_2: (...a) => {
            const xs = a.length === 3 ? a[1] : a[0], k = a[a.length - 1];
            if (xs === null || xs === undefined) throw nullRef();
            return xs[fromEndIndex(xs.length, k)];
        },
        Spread_1: (t, parts) => spread(t, parts),
        SpreadList_1: (t, parts) => spread(t, parts),
    };
    const TupleLibrary = {
        Create_2: (ta, tb, a, b) => tup([ta, tb], a, b),
        Create_3: (ta, tb, tc, a, b, c) => tup([ta, tb, tc], a, b, c),
        Item1_1: (...a) => a[a.length - 1].i[0],
        Item2_1: (...a) => a[a.length - 1].i[1],
        Item3_1: (...a) => a[a.length - 1].i[2],
    };

    // ---------- 표준 라이브러리 (이름_매개변수 수, 제네릭은 타입을 먼저 받음) ----------
    const out = (text) => c.io.write(text);
    const L = {
        ConsoleLibrary: {
            Write_1: (v) => out(show(v)),
            WriteLine_1: (v) => out(show(v) + '\n'),
            WriteLine_0: () => out('\n'),
            ReadLine_0: () => { const line = c.io.readLine(); return line === undefined ? null : line; },
        },
        TimeLibrary: {
            Wait_1: (ms) => wait(ms),
        },
        MathLibrary: {
            Abs_1: (t, x) => t.abs(x),
            Max_2: (t, a, b) => t.max(a, b),
            Min_2: (t, a, b) => t.min(a, b),
            Sign_1: (t, x) => t.sign(x),
            Clamp_3: (t, x, lo, hi) => t.min(t.max(x, lo), hi),
            Sqrt_1: Math.sqrt, Pow_2: Math.pow, Sin_1: Math.sin, Cos_1: Math.cos, Tan_1: Math.tan,
            Asin_1: Math.asin, Acos_1: Math.acos, Atan_1: Math.atan, Atan2_2: Math.atan2,
            Log_1: Math.log,
            Log_2: (x, b) => {
                if (x !== x) return x;
                if (b !== b) return b;
                if (b === 1) return NaN;
                if (x !== 1 && (b === 0 || b === Infinity)) return NaN;
                return Math.log(x) / Math.log(b);
            }, Log10_1: Math.log10, Exp_1: Math.exp,
            Floor_1: Math.floor, Ceiling_1: Math.ceil, Truncate_1: Math.trunc,
            Round_1: (x) => roundAway(x),
            Round_2: (x, d) => {
                if (d < 0 || d > 15) throw index();
                const p = 10 ** d;
                return roundAway(x * p) / p;
            },
            Cbrt_1: cbrt, Log2_1: Math.log2, Sinh_1: Math.sinh, Cosh_1: Math.cosh, Tanh_1: Math.tanh,
            Hypot_2: (x, y) => {
                if (x === Infinity || x === -Infinity || y === Infinity || y === -Infinity) return Infinity;
                if (x !== x || y !== y) return NaN;
                const a = Math.abs(x), b = Math.abs(y), big = Math.max(a, b), small = Math.min(a, b);
                if (big === 0) return 0;
                const r = small / big;
                return big * Math.sqrt(1 + r * r);
            },
            IsNaN_1: (x) => x !== x,
            IsInfinity_1: (x) => x === Infinity || x === -Infinity,
            IsFinite_1: (x) => Number.isFinite(x),
            Lerp_3: (a, b, t) => a + (b - a) * t,
            Gcd_2: (a, b) => { const g = gcdBig(BigInt(a), BigInt(b)); if (g > I64_MAX) throw overflow(); return lnorm(g); },
            Lcm_2: (a, b) => {
                let x = BigInt(a), y = BigInt(b);
                if (x === 0n || y === 0n) return 0;
                if (x < 0n) x = -x;
                if (y < 0n) y = -y;
                const r = x / gcdBig(x, y) * y;
                if (r > I64_MAX) throw overflow();
                return lnorm(r);
            },
        },
        RandomLibrary: {
            Next_0: () => Math.floor(random() * 2147483647),
            Next_1: (max) => { if (max < 0) throw index(); return Math.floor(random() * max); },
            Next_2: (min, max) => { if (min > max) throw index(); return min + Math.floor(random() * (max - min)); },
            NextDouble_0: () => random(),
            Secure_1: (max) => secure(0, max),
            Secure_2: (min, max) => secure(min, max),
        },
        StringLibrary: {
            Trim_1: (s) => trimEnd(trimStart(str(s))),
            TrimStart_1: (s) => trimStart(str(s)),
            TrimEnd_1: (s) => trimEnd(str(s)),
            Split_2: (s, sep) => { str(sep); str(s); return sep === '' ? [s] : s.split(sep); },
            Join_2: (t, sep, items) => {
                let s = '';
                const n = list(items).length;
                for (let i = 0; i < n; i++) s = shown(s + (i > 0 && sep !== null ? sep : '') + t.show(items[i]));
                return s;
            },
            Repeat_2: (s, n) => { if (n < 0) throw err('반복 횟수는 0 이상이어야 합니다.', 'InvalidArgument'); limitLength(str(s).length * n); return s.repeat(n); },
            Contains_2: (s, v) => str(s).indexOf(str(v)) >= 0,
            StartsWith_2: (s, v) => str(s).startsWith(str(v)),
            EndsWith_2: (s, v) => str(s).endsWith(str(v)),
            IndexOf_2: (s, v) => str(s).indexOf(str(v)),
            LastIndexOf_2: (s, v) => str(s).lastIndexOf(str(v)),
            Replace_3: (s, a, b) => { if (str(a) === '') throw err('바꿀 문자열이 비어 있습니다.', 'InvalidArgument'); return str(s).split(a).join(b === null ? '' : b); },
            Substring_2: (s, start) => { if (start < 0 || start > str(s).length) throw index(); return s.slice(start); },
            Substring_3: (s, start, n) => { if (start < 0 || n < 0 || start + n > str(s).length) throw index(); return s.substr(start, n); },
            ToUpper_1: (s) => mapChars(str(s), upperChar),
            ToLower_1: (s) => mapChars(str(s), lowerChar),
            IsNullOrEmpty_1: (s) => s === null || s === '',
            Reverse_1: (s) => str(s).split('').reverse().join(''),
            Compare_2: (a, b) => {
                if (a === b) return 0;
                if (a === null) return -1;
                if (b === null) return 1;
                const n = Math.min(a.length, b.length);
                for (let i = 0; i < n; i++)
                    if (a.charCodeAt(i) !== b.charCodeAt(i))
                        return a.charCodeAt(i) - b.charCodeAt(i);
                return a.length - b.length;
            },
            Concat_2: (a, b) => (a === null ? '' : a) + (b === null ? '' : b),
            PadLeft_2: (s, w) => { str(s); limitLength(w); if (w < 0) throw index(); return s.padStart(w); },
            PadRight_2: (s, w) => { str(s); limitLength(w); if (w < 0) throw index(); return s.padEnd(w); },
            ToCharArray_1: (s) => str(s).split(''),
            FromChars_1: (cs) => list(cs).join(''),
            PadLeft_3: (s, w, ch) => { str(s); limitLength(w); if (w < 0) throw index(); return s.length >= w ? s : ch.repeat(w - s.length) + s; },
            PadRight_3: (s, w, ch) => { str(s); limitLength(w); if (w < 0) throw index(); return s.length >= w ? s : s + ch.repeat(w - s.length); },
            IsNullOrWhiteSpace_1: (s) => {
                if (s === null) return true;
                for (let i = 0; i < s.length; i++) if (!isWhite(s.charCodeAt(i))) return false;
                return true;
            },
            IndexOf_3: (s, v, start) => { str(s); if (start < 0 || start > s.length) throw index(); return s.indexOf(str(v), start); },
            Insert_3: (s, i, v) => { str(s); if (i < 0 || i > s.length) throw index(); limitLength(s.length + str(v).length); return s.slice(0, i) + v + s.slice(i); },
            Remove_2: (s, start) => { str(s); if (start < 0 || start > s.length) throw index(); return s.slice(0, start); },
            Remove_3: (s, start, n) => { str(s); if (start < 0 || n < 0 || start + n > s.length) throw index(); return s.slice(0, start) + s.slice(start + n); },
            EqualsIgnoreCase_2: (a, b) => {
                if (a === null || b === null) return a === b;
                if (a.length !== b.length) return false;
                for (let i = 0; i < a.length; i++) if (upperChar(a[i]) !== upperChar(b[i])) return false;
                return true;
            },
            Format_2: (t0, f, a) => textFormat(f, [[t0, a]]),
            Format_3: (t0, t1, f, a, b) => textFormat(f, [[t0, a], [t1, b]]),
            Format_4: (t0, t1, t2, f, a, b, x) => textFormat(f, [[t0, a], [t1, b], [t2, x]]),
            Format_5: (t0, t1, t2, t3, f, a, b, x, y) => textFormat(f, [[t0, a], [t1, b], [t2, x], [t3, y]]),
            Format_6: (t0, t1, t2, t3, t4, f, a, b, x, y, z) => textFormat(f, [[t0, a], [t1, b], [t2, x], [t3, y], [t4, z]]),
        },
        CharLibrary: {
            IsDigit_1: (ch) => digit.test(ch),
            IsLetter_1: (ch) => letter.test(ch),
            IsLetterOrDigit_1: (ch) => letter.test(ch) || digit.test(ch),
            IsWhiteSpace_1: (ch) => isWhite(ch.charCodeAt(0)),
            IsUpper_1: (ch) => upper.test(ch),
            IsLower_1: (ch) => lower.test(ch),
            ToUpper_1: upperChar,
            ToLower_1: lowerChar,
        },
        ConvertLibrary: {
            ToInt32_1: (s) => parseInteger(s, -2147483648, 2147483647),
            ToInt64_1: (s) => parseInteger(s, '-9223372036854775808', '9223372036854775807'),
            ToDouble_1: (s) => parseReal(s),
            ToBoolean_1: (s) => {
                const t = trimEnd(trimStart(str(s)));
                if (t === 'true' || t === 'True') return true;
                if (t === 'false' || t === 'False') return false;
                throw format();
            },
            ToString_1: (t, v) => t.show(v),
            // ToString<T>(T, string 서식)과 ToString(long, int 진법)
            ToString_2: (...a) => a.length === 3 ? formatValue(a[0], a[1], a[2]) : (checkRadix(a[1]), BigInt(a[0]).toString(a[1])),
            ToInt64_2: parseRadix,
            TryToInt32_1: (s) => tryParse(() => parseInteger(s, -2147483648, 2147483647)),
            TryToInt64_1: (s) => tryParse(() => parseInteger(s, '-9223372036854775808', '9223372036854775807')),
            TryToDouble_1: (s) => tryParse(() => parseReal(s)),
            TryToBoolean_1: (s) => {
                if (s === null) return null;
                const t = trimEnd(trimStart(s));
                return t === 'true' || t === 'True' ? true : t === 'false' || t === 'False' ? false : null;
            },
        },
        ListLibrary: {
            New_0: (t) => newList(t, []),
            Add_2: (t, l, x) => { limitCount(list(l).length + 1); if (c.maxMemory > 0) charge(bytesOf(t)); l.push(x); },
            AddRange_2: (t, l, xs) => { list(l); const copy = list(xs).slice(); limitCount(l.length + copy.length); if (c.maxMemory > 0) charge(copy.length * bytesOf(t)); for (const x of copy) l.push(x); },
            Insert_3: (t, l, i, x) => { limitCount(list(l).length + 1); if (i < 0 || i > l.length) throw index(); if (c.maxMemory > 0) charge(bytesOf(t)); l.splice(i, 0, x); },
            RemoveAt_2: (t, l, i) => { if (i < 0 || i >= list(l).length) throw index(); l.splice(i, 1); },
            Remove_2: (t, l, x) => { const i = indexOf(t, list(l), x); if (i < 0) return false; l.splice(i, 1); return true; },
            Clear_1: (t, l) => { list(l).length = 0; },
            Contains_2: (t, l, x) => indexOf(t, list(l), x) >= 0,
            IndexOf_2: (t, l, x) => indexOf(t, list(l), x),
            Reverse_1: (t, l) => { list(l).reverse(); },
            Copy_1: (t, l) => newList(t, list(l).slice()),
            Concat_2: (t, a, b) => { limitCount(list(a).length + list(b).length); return newList(t, a.concat(b)); },
            Except_2: (t, a, b) => { list(b); return newList(t, list(a).filter((x) => indexOf(t, b, x) < 0)); },
            ForEach_2: (t, l, f) => { list(l); for (let i = 0; i < l.length; i++) f(l[i]); },
            Any_2: (t, l, f) => { list(l); for (let i = 0; i < l.length; i++) if (f(l[i])) return true; return false; },
            All_2: (t, l, f) => { list(l); for (let i = 0; i < l.length; i++) if (!f(l[i])) return false; return true; },
            Count_2: (t, l, f) => { list(l); let n = 0; for (let i = 0; i < l.length; i++) if (f(l[i])) n++; return n; },
            Where_2: (t, l, f) => { list(l); const r = newList(t, []); for (let i = 0; i < l.length; i++) if (f(l[i])) r.push(l[i]); return r; },
            Select_2: (t, r, l, f) => { list(l); const out = newList(r, []); for (let i = 0; i < l.length; i++) out.push(f(l[i])); return out; },
            Aggregate_2: (t, l, f) => { if (list(l).length === 0) throw empty(); let acc = l[0]; for (let i = 1; i < l.length; i++) acc = f(acc, l[i]); return acc; },
            Aggregate_3: (t, a, l, seed, f) => { list(l); let acc = seed; for (let i = 0; i < l.length; i++) acc = f(acc, l[i]); return acc; },
            FindIndex_2: (t, l, f) => { list(l); for (let i = 0; i < l.length; i++) if (f(l[i])) return i; return -1; },
            First_1: (t, l) => { if (list(l).length === 0) throw empty(); return l[0]; },
            Last_1: (t, l) => { if (list(l).length === 0) throw empty(); return l[l.length - 1]; },
            Sum_1: (t, l) => { list(l); let acc = t.from(0); for (let i = 0; i < l.length; i++) acc = t.add(acc, l[i]); return acc; },
            Max_1: (t, l) => { if (list(l).length === 0) throw empty(); let acc = l[0]; for (let i = 1; i < l.length; i++) acc = t.max(acc, l[i]); return acc; },
            Min_1: (t, l) => { if (list(l).length === 0) throw empty(); let acc = l[0]; for (let i = 1; i < l.length; i++) acc = t.min(acc, l[i]); return acc; },
            Sort_1: (t, l) => sortInPlace(list(l), t.cmp),
            Sort_2: (t, l, less) => mergeSortInPlace(list(l), less),
            ToArray_1: (t, l) => newList(t, list(l).slice()),
            Slice_3: (t, l, start, n) => { if (start < 0 || n < 0 || start > list(l).length - n) throw index(); return newList(t, l.slice(start, start + n)); },
            Take_2: (t, l, n) => newList(t, list(l).slice(0, Math.max(0, Math.min(n, l.length)))),
            Skip_2: (t, l, n) => newList(t, list(l).slice(Math.max(0, Math.min(n, l.length)))),
            Distinct_1: (t, l) => { list(l); const seen = new Slots(), r = newList(t, []); for (const x of l) if (seen.index(x) < 0) { seen.add(x, true); r.push(x); } return r; },
            OrderBy_2: (t, k, l, f) => sortedBy(t, k, list(l), f, false),
            OrderByDescending_2: (t, k, l, f) => sortedBy(t, k, list(l), f, true),
            GroupBy_2: (t, k, l, f) => {
                list(l);
                const d = new JDict(k, T.ref);
                for (const x of l) {
                    const key = nk(f(x));
                    const i = d.s.index(key);
                    if (i < 0) d.s.add(key, newList(t, [x])); else d.s.v[i].push(x);
                }
                return d;
            },
            ToDictionary_3: (t, k, v, l, fk, fv) => {
                list(l);
                const d = new JDict(k, v);
                for (const x of l) {
                    const key = nk(fk(x)), value = fv(x);
                    if (d.s.index(key) >= 0) throw err(`키 '${k.show(key)}'이(가) 이미 있습니다.`, 'DuplicateKey');
                    d.s.add(key, value);
                }
                return d;
            },
            ToHashSet_1: (t, l) => { list(l); const s = new JSet(t); for (const x of l) s.add(x); return s; },
            Find_2: (t, l, f) => { list(l); for (let i = 0; i < l.length; i++) if (f(l[i])) return l[i]; throw err('조건에 맞는 원소가 없습니다.', 'NotFound'); },
            RemoveAll_2: (t, l, f) => {
                list(l);
                const keep = [];
                for (const x of l) if (!f(x)) keep.push(x);
                const removed = l.length - keep.length;
                l.length = 0;
                for (const x of keep) l.push(x);
                return removed;
            },
            Pop_1: (t, l) => { if (list(l).length === 0) throw empty(); return l.pop(); },
            Zip_3: (a, b, r, x, y, f) => { list(x); list(y); const n = Math.min(x.length, y.length), out = newList(r, []); for (let i = 0; i < n; i++) out.push(f(x[i], y[i])); return out; },
            LastIndexOf_2: (t, l, x) => lastIndexOf(t, list(l), x),
            BinarySearch_2: (t, l, x) => search(t, list(l), x),
            Shuffle_2: (t, l, r) => { nn(r); shuffle(l, (n) => r.next(n)); },
            Average_1: (t, l) => { if (list(l).length === 0) throw empty(); let sum = 0; for (const x of l) sum += Number(x); return sum / l.length; },
        },
        ...Collections,
        BigIntLibrary,
        JsonLibrary,
        JsonValueLibrary,
        DateTimeLibrary,
        TimeSpanLibrary,
        ClockLibrary,
        StopwatchLibrary,
        StringBuilderLibrary,
        Base64Library,
        HashLibrary,
        GuidLibrary,
        SeededRandomLibrary,
        ShuffleLibrary,
        ArrayLibrary: {
            Range_1: (t, n) => newList(t, range(t, 0, n)),
            Range_2: (t, s, n) => newList(t, range(t, s, n)),
            New_1: (t, n) => { if (n < 0) throw overflow(); limitCount(n); return newList(t, new Array(n).fill(t.def)); },
            Sort_1: (t, a) => sortInPlace(list(a), t.cmp),
            Sort_2: (t, a, less) => mergeSortInPlace(list(a), less),
            Reverse_1: (t, a) => { list(a).reverse(); },
            IndexOf_2: (t, a, x) => indexOf(t, list(a), x),
            ToList_1: (t, a) => newList(t, list(a).slice()),
            Contains_2: (t, a, x) => indexOf(t, list(a), x) >= 0,
            LastIndexOf_2: (t, a, x) => lastIndexOf(t, list(a), x),
            Fill_2: (t, a, x) => { list(a).fill(x); },
            Copy_1: (t, a) => newList(t, list(a).slice()),
            Slice_3: (t, a, start, n) => { if (start < 0 || n < 0 || start > list(a).length - n) throw index(); return newList(t, a.slice(start, start + n)); },
            BinarySearch_2: (t, a, x) => search(t, list(a), x),
            ...ArrayModule,
        },
        ArrayRefLibrary: ArrayOptions,
        ArrayRandomLibrary,
        RangeLibrary,
        TupleLibrary,
    };

    function lastIndexOf(t, l, x) {
        for (let i = l.length - 1; i >= 0; i--)
            if (t.eq(l[i], x))
                return i;
        return -1;
    }

    function search(t, l, x) {
        let lo = 0, hi = l.length - 1;
        while (lo <= hi) {
            const i = lo + ((hi - lo) >> 1);
            const c = t.cmp(l[i], x);
            if (c === 0) return i;
            if (c < 0) lo = i + 1; else hi = i - 1;
        }
        return ~lo;
    }

    function sortedBy(t, k, l, f, descending) {
        const keys = l.map((x) => f(x));
        const order = keys.map((_, i) => i);
        order.sort((a, b) => { let r = k.cmp(keys[a], keys[b]); if (descending) r = -r; return r !== 0 ? r : a - b; });
        return newList(t, order.map((i) => l[i]));
    }

    function indexOf(t, l, x) {
        for (let i = 0; i < l.length; i++)
            if (t.eq(l[i], x))
                return i;
        return -1;
    }

    function roundAway(x) {
        if (!Number.isFinite(x)) return x;
        const r = Math.round(Math.abs(x));
        // Math.round는 .5를 위로 올림 (0에서 먼 쪽과 같음), 부호는 되돌림
        return x < 0 ? -r : r;
    }

    // 실행마다 다른 난수 (xorshift가 아니라 Math.random: .NET과 같은 수열은 아님)
    const random = () => Math.random();
    function secure(min, max) {
        if (min >= max) throw index();
        const range = max - min;
        const g = typeof crypto !== 'undefined' && crypto.getRandomValues ? crypto : null;
        if (!g) return min + Math.floor(Math.random() * range);
        const buf = new Uint32Array(1);
        const limit = Math.floor(4294967296 / range) * range;
        do g.getRandomValues(buf); while (buf[0] >= limit);
        return min + (buf[0] % range);
    }

    // ---------- import ----------
    function importUnit(index, run, depth) {
        if (c.executed.has(index))
            return;
        c.executed.add(index);
        const pos = c.pos;
        run(depth);
        c.pos = pos;
    }

    // ---------- 호스트 함수 (io.host의 함수, 이름은 전체 이름) ----------
    function host(name) {
        const f = c.io && c.io.host ? c.io.host[name] : undefined;
        if (typeof f !== 'function')
            return (...args) => { throw new JyunoFailure(`호스트 함수 '${name}'이(가) 없습니다.`, 'host'); };
        return (...args) => {
            try {
                return f(...args.map(plain));
            }
            catch (e) {
                if (e instanceof JyunoFailure) throw e;
                const f2 = new JyunoFailure(e && e.message ? e.message : String(e), 'host');
                f2.native = e;
                throw f2;
            }
        };
    }

    // ---------- 실행 ----------
    /**
     * 프로그램을 실행. io: { write(text), readLine() → string|null, host: { '이름': 함수 }, callDepthLimit, memoryLimit }.
     * 결과: { status: 'ok', value, text, memory } 또는 { status: 'error'|'throw'|'limit'|'host', code, message, line, file, value, memory }
     * (code: 오류의 종류, .NET의 JyunoErrorCode의 이름. memory: 만든 값의 어림 크기, 바이트)
     */
    function run(io, files, program, limit, limits) {
        c.io = io;
        c.files = files;
        c.pos = 0;
        c.depth = 0;
        $why = undefined;
        // 0도 상한 (함수를 부를수 없음): || 는 0을 버리므로 ??
        c.limit = io.callDepthLimit ?? limit ?? 1000;
        if (limits) [c.maxString, c.maxCount, c.maxBits, c.maxJsonDepth, c.maxMemory] = limits;
        // 0이나 음수는 끔. io.memoryLimit으로 바꿀수 있음
        if (io.memoryLimit !== undefined && io.memoryLimit !== null) c.maxMemory = io.memoryLimit;
        c.maxMemory = c.maxMemory > 0 ? c.maxMemory : 0;
        c.memory = 0;
        c.executed = new Set([0]);
        ttls.length = 0;
        showing = null;
        c.checks = ttls.length > 0 ? 1 : 0;
        try {
            const value = program();
            return { status: 'ok', value: plain(value), type: value instanceof JBox ? value.t.name : null, text: show(value), memory: c.memory };
        }
        catch (e) {
            let f = failure(e);
            const { file, line } = place(f.pos);
            if (f.kind === 'thrown') {
                // 메시지를 만들다 한도를 넘으면 그 오류로 끝남
                try { f.message = show(f.value); }
                catch (e2) { f = failure(e2); }
            }
            const status = f.kind === 'thrown' ? 'throw' : f.kind === 'limit' ? 'limit' : f.kind === 'host' ? 'host' : 'error';
            return { status, code: f.code, message: f.message, line, file, value: plain(f.value), error: f.native || f, memory: c.memory };
        }
    }

    return {
        c, L, T, show, showFloat, concat, concatStrings, objectEquals, i32, u32, i64, u64, cv, fit, unwrap, unbox, unboxn, cast, toIndex,
        floats, enter, slowTick, tick, back, deep, pushTtl, popTtl, isTtlOf, thrown, raise, failure, catchValue, box, boxn, plain, err, div0,
        importUnit, host, run, nullRef, JClass, define, nn, copyValue, JVal, bi, S, track,
    };
})();
