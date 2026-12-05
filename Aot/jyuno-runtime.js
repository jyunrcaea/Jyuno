// Jyuno Native JS 런타임: 값, 연산, 오류, 표준 라이브러리.
// 생성기(Jyuno.Aot.JavaScriptGenerator)가 만든 코드 앞에 그대로 붙습니다.
// 결과(출력, 오류 메시지, 줄 번호)가 Interpret, JIT와 같도록 .NET의 동작을 따릅니다.
// long/ulong은 안전한 정수(2^53 미만)면 number, 그보다 크면 BigInt로 둡니다 (값마다 한가지 모양).
const $ = (() => {
    'use strict';
    const MAX = 9007199254740991, MAXB = 9007199254740991n, MINB = -9007199254740991n;
    const I64_MIN = -(2n ** 63n);

    // ---------- 실행 상태 (Native JS에는 스레드가 없으므로 하나) ----------
    const c = { line: 0, unit: 0, depth: 0, limit: 1000, checks: 0, files: [], io: null, executed: null, rng: null };
    const ttls = [];

    // ---------- 오류 ----------
    // kind: error(잡을수 있음), thrown(throw 값, 잡을수 있음), limit, ttl, host, cancel (잡을수 없음)
    class JyunoFailure extends Error {
        constructor(message, kind, value) {
            super(message);
            this.kind = kind || 'error';
            this.value = value;
            this.jline = c.line;
            this.junit = c.unit;
        }
    }
    const err = (message) => new JyunoFailure(message, 'error');
    const div0 = () => err('0으로 나눌수 없습니다.');
    const overflow = () => err('값이 타입의 범위를 벗어났습니다.');
    const index = () => err('인덱스가 범위를 벗어났습니다.');
    const nullRef = () => err('null을 처리할수 없습니다.');
    const format = () => err('문자열의 형식이 올바르지 않습니다.');
    const empty = () => err('빈 리스트입니다.');

    /** catch 변수 (.NET의 JyunoError): Message, Value, Line */
    class ErrorValue {
        constructor(message, value, line, source) {
            this.Message = message;
            this.Value = value;
            this.Line = line;
            this.$src = source;
        }
        toString() { return this.Message; }
    }

    /** JS의 예외를 Jyuno의 오류로 (잡을수 없는 오류면 null) */
    function failure(e) {
        if (e instanceof JyunoFailure)
            return e;
        if (e instanceof RangeError && /call stack/i.test(e.message)) {
            const f = new JyunoFailure('스택이 부족합니다. (함수 호출이나 식이 너무 깊음)', 'limit');
            return f;
        }
        if (e instanceof TypeError)
            return Object.assign(nullRef(), { jline: c.line, junit: c.unit, native: e });
        return Object.assign(err(e && e.message ? e.message : String(e)), { native: e });
    }

    /** catch: 잡을수 있는 오류면 catch 변수의 값, 아니면 다시 던짐 */
    function catchValue(e) {
        const f = failure(e);
        if (f.kind !== 'error' && f.kind !== 'thrown')
            throw f;
        return new ErrorValue(f.kind === 'thrown' ? show(f.value) : f.message, f.kind === 'thrown' ? f.value : f.message, f.jline, f);
    }

    const thrown = (value) => new JyunoFailure(show(value), 'thrown', value);

    // ---------- 함수 호출과 확인 지점 ----------
    function enter() {
        if (++c.depth > c.limit) {
            c.depth--;
            throw new JyunoFailure(`함수 호출이 너무 깊습니다. (최대 ${c.limit})`, 'limit');
        }
        if (c.checks)
            slowTick();
    }

    const now = typeof performance !== 'undefined' ? () => performance.now() : () => Date.now();

    function slowTick() {
        if (ttls.length > 0) {
            const t = now();
            for (const frame of ttls)
                if (t >= frame.deadline)
                    throw new JyunoFailure('ttl의 시간이 지났습니다.', 'ttl', frame);
        }
    }

    function pushTtl(seconds) {
        if (Number.isNaN(seconds) || seconds <= 0)
            return null;
        const frame = { deadline: now() + seconds * 1000 };
        ttls.push(frame);
        c.checks = 1;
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
            throw err('기다릴 시간은 0 이상이어야 합니다.');
        if (c.checks)
            slowTick();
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
                slowTick();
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
        if (v instanceof ErrorValue) return v.Message;
        if (v instanceof JObj) return v.show();
        if (Array.isArray(v)) {
            const f = v.$f;
            let s = '[';
            for (let i = 0; i < v.length; i++) {
                if (i > 0) s += ', ';
                s += f && v[i] !== null ? showFloat(v[i]) : show(v[i]);
            }
            return s + ']';
        }
        return String(v);
    }

    const concat = (a, b) => show(a) + show(b);
    const concatStrings = (a, b) => (a === null ? 'null' : a) + (b === null ? 'null' : b);

    /** object끼리의 == (.NET의 Equals: 값 타입은 같은 타입의 같은 값, 문자열은 내용, 그 외는 참조) */
    function objectEquals(a, b) {
        if (a === b) return true;
        if (a instanceof JObj) return a.equals(b);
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

    // ---------- 클래스, 구조체, 인터페이스 (.NET의 ScriptClass, ScriptObject) ----------
    /** 타입 정보. kind: 0 클래스, 1 구조체, 2 인터페이스. defaults: 필드마다 처음 값을 만드는 함수, floats: float 필드 (보일 때) */
    class JClass {
        constructor(name, kind, base, fields, defaults, floats, interfaces) {
            this.name = name;
            this.kind = kind;
            this.base = base;
            this.fields = fields;
            this.defaults = defaults;
            this.floats = floats;
            this.interfaces = new Set(interfaces);
            this.table = [];
            this.islots = new Map();
        }
        is(t) {
            if (t.kind === 2) return this.interfaces.has(t);
            for (let c = this; c !== null; c = c.base)
                if (c === t) return true;
            return false;
        }
        make() {
            const n = this.defaults.length, f = new Array(n);
            for (let i = 0; i < n; i++) f[i] = this.defaults[i]();
            return new JObj(this, f);
        }
        /** 인터페이스 메서드 (인터페이스 안의 순서) */
        im(itf, index) { return this.table[this.islots.get(itf)[index]]; }
    }

    let showing = null;
    class JObj {
        constructor(cls, f) { this.$c = cls; this.f = f; }
        copy(cls, count) {
            const f = new Array(count);
            for (let i = 0; i < count; i++) {
                const v = this.f[i];
                f[i] = v instanceof JObj && v.$c.kind === 1 ? v.copy(v.$c, v.f.length) : v;
            }
            return new JObj(cls, f);
        }
        equals(o) {
            if (this.$c.kind !== 1) return this === o;
            if (!(o instanceof JObj) || o.$c !== this.$c) return false;
            for (let i = 0; i < this.f.length; i++)
                if (!fieldEquals(this.f[i], o.f[i])) return false;
            return true;
        }
        show() {
            if (showing === null) showing = new Set();
            const seen = showing;
            const cls = this.$c;
            if (seen.has(this)) return cls.name + ' { ... }';
            seen.add(this);
            try {
                let s = cls.name + ' {';
                for (let i = 0; i < this.f.length; i++) {
                    const v = this.f[i];
                    s += (i === 0 ? ' ' : ', ') + cls.fields[i] + ' = ' + (cls.floats[i] && typeof v === 'number' ? showFloat(v) : show(v));
                }
                return s + (this.f.length === 0 ? '}' : ' }');
            } finally {
                seen.delete(this);
            }
        }
        toString() { return this.show(); }
    }
    // 구조체의 필드 비교 (ScriptObject.FieldEquals): 실수는 ==, object 필드는 Equals
    function fieldEquals(a, b) {
        if (a === null || a === undefined) return b === null || b === undefined;
        if (a instanceof JObj) return a.$c.kind === 1 ? a.equals(b) : a === b;
        if (a instanceof JBox) return objectEquals(a, b);
        return a === b;
    }
    const nn = (o) => { if (o === null || o === undefined) throw nullRef(); return o; };
    const copy = (o) => o === null ? null : o.copy(o.$c, o.f.length);
    const slice = (o, cls) => o === null ? null : o.copy(cls, cls.defaults.length);
    /** a -> T: T(또는 그 자식)면 그 값 (구조체는 복사본), 아니면 null */
    function as(o, cls) {
        if (!(o instanceof JObj) || !o.$c.is(cls)) return null;
        return cls.kind === 1 ? o.copy(cls, cls.defaults.length) : o;
    }
    /** 필드에 대입 (값을 계산한 뒤 null 확인, .NET과 같은 순서) */
    function fset(o, i, v) {
        if (o === null || o === undefined) throw nullRef();
        o.f[i] = v;
    }

    // ---------- 정수 연산 ----------
    const big = (x) => typeof x === 'bigint' ? x : BigInt(x);
    const lnorm = (b) => b >= MINB && b <= MAXB ? Number(b) : b;
    const unorm = (b) => b <= MAXB ? Number(b) : b;
    const isZero = (x) => x === 0 || x === 0n;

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
            if (typeof a === 'number' && typeof b === 'number') { const r = a + b; if (r <= MAX && r >= -MAX) return r; }
            return lnorm(BigInt.asIntN(64, big(a) + big(b)));
        },
        sub(a, b) {
            if (typeof a === 'number' && typeof b === 'number') { const r = a - b; if (r <= MAX && r >= -MAX) return r; }
            return lnorm(BigInt.asIntN(64, big(a) - big(b)));
        },
        mul(a, b) {
            if (typeof a === 'number' && typeof b === 'number') { const r = a * b; if (r <= MAX && r >= -MAX) return r + 0; }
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
        not(a) { return typeof a === 'number' && a > -MAX ? -a - 1 : lnorm(BigInt.asIntN(64, ~big(a))); },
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

    function unwrap(x) {
        if (x === null || x === undefined) throw err('null인 값을 썼습니다.');
        return x;
    }

    const box = (v, t) => new JBox(v, t);
    const boxn = (v, t) => v === null ? null : new JBox(v, t);
    const plain = (x) => x instanceof JBox ? x.v : x;
    const badCast = () => err('값의 타입을 바꿀수 없습니다.');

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
        throw err('At least one object must implement IComparable.');
    };
    const nanSign = () => err('Function does not accept floating point Not-a-Number values.');
    function objectCmp(a, b) {
        if (a instanceof JBox && b instanceof JBox && a.t === b.t) return a.t.cmp(a.v, b.v);
        if (typeof a === 'string' && typeof b === 'string') return a < b ? -1 : a > b ? 1 : 0;
        if (typeof a === 'boolean' && typeof b === 'boolean') return a === b ? 0 : a ? 1 : -1;
        return notComparable(a, b);
    }
    function intType(name, def, wrap, opts) {
        return Object.assign({
            name, def, eq: (a, b) => a === b, cmp: numCmp, show,
            add: (a, b) => wrap(a + b), abs: (a) => a < 0 ? wrap(-a) : a, sign: (a) => a < 0 ? -1 : a > 0 ? 1 : 0,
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
            add: i64.add, from: (i) => i,
            abs: (a) => { if (a === I64_MIN) throw overflow(); return a < 0 ? i64.neg(a) : a; },
        }),
        u64: intType('ulong', 0, (x) => x, { add: u64.add, abs: (a) => a, sign: (a) => isZero(a) ? 0 : 1, from: (i) => cv.u64(i) }),
        f64: {
            name: 'double', def: 0, eq: realEq, cmp: realCmp, show: showDouble, num: true,
            add: (a, b) => a + b, abs: Math.abs, max: (a, b) => (a !== a || b !== b) ? NaN : Math.max(a, b), min: (a, b) => (a !== a || b !== b) ? NaN : Math.min(a, b),
            sign(a) { if (a !== a) throw nanSign(); return a < 0 ? -1 : a > 0 ? 1 : 0; },
            from: (i) => Number(i),
        },
        f32: {
            name: 'float', def: 0, eq: realEq, cmp: realCmp, show: showFloat, num: true, float: true,
            add: (a, b) => Math.fround(a + b), abs: Math.abs, max: (a, b) => (a !== a || b !== b) ? NaN : Math.max(a, b), min: (a, b) => (a !== a || b !== b) ? NaN : Math.min(a, b),
            sign(a) { if (a !== a) throw nanSign(); return a < 0 ? -1 : a > 0 ? 1 : 0; },
            from: (i) => Math.fround(Number(i)),
        },
        bool: { name: 'bool', def: false, eq: (a, b) => a === b, cmp: (a, b) => a === b ? 0 : a ? 1 : -1, show },
        char: { name: 'char', def: '\0', eq: (a, b) => a === b, cmp: (a, b) => a < b ? -1 : a > b ? 1 : 0, show },
        string: { name: 'string', def: null, eq: (a, b) => a === b, cmp: (a, b) => a === null ? (b === null ? 0 : -1) : b === null ? 1 : a < b ? -1 : a > b ? 1 : 0, show },
        ref: { name: 'object', def: null, eq: (a, b) => a === b, cmp: notComparable, show },
        user: { name: 'object', def: null, eq: (a, b) => a === b || (a instanceof JObj && a.equals(b)), cmp: notComparable, show },
        obj: { name: 'object', def: null, eq: objectEquals, cmp: objectCmp, show },
    };
    // T?: null은 값보다 작음
    T.nullable = (inner) => ({
        name: inner.name + '?', def: null, float: inner.float, show: (v) => v === null ? 'null' : inner.show(v),
        eq: (a, b) => a === null || b === null ? a === b : inner.eq(a, b),
        cmp: (a, b) => a === null ? (b === null ? 0 : -1) : b === null ? 1 : inner.cmp(a, b),
    });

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
        let sorted;
        try {
            sorted = items.slice().sort(cmp);
        }
        catch (e) {
            // .NET의 정렬은 비교 중에 난 예외를 InvalidOperationException으로 감쌈
            const f = failure(e);
            if (f.kind === 'error' || f.kind === 'thrown') throw err('Failed to compare two elements in the array.');
            throw f;
        }
        for (let i = 0; i < sorted.length; i++)
            items[i] = sorted[i];
    }
    const byLess = (less) => (a, b) => less(a, b) ? -1 : less(b, a) ? 1 : 0;

    function range(t, start, count) {
        if (count < 0) throw err('개수는 0 이상이어야 합니다.');
        const n = Number(count), s = typeof start === 'bigint' ? start : start;
        const result = new Array(n);
        if (t === T.i64 && typeof s === 'number' && s + n <= MAX) {
            for (let i = 0; i < n; i++) result[i] = s + i;
            return result;
        }
        for (let i = 0; i < n; i++) result[i] = t.from(i64.add(s, i));
        return result;
    }

    const newList = (t, items) => t.float ? floats(items) : items;

    // ---------- 표준 라이브러리 (이름_매개변수 수, 제네릭은 타입을 먼저 받음) ----------
    const out = (text) => c.io.write(text);
    const L = {
        ConsoleLibrary: {
            Write_1: (v) => out(show(v)),
            WriteLine_1: (v) => out(show(v) + '\n'),
            WriteLine_0: () => out('\n'),
            ReadLine_0: () => { const line = c.io.readLine(); return line === null || line === undefined ? '' : line; },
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
            Join_2: (t, sep, items) => list(items).map((x) => t.show(x)).join(sep === null ? '' : sep),
            Repeat_2: (s, n) => { if (n < 0) throw err('반복 횟수는 0 이상이어야 합니다.'); return str(s).repeat(n); },
            Contains_2: (s, v) => str(s).indexOf(str(v)) >= 0,
            StartsWith_2: (s, v) => str(s).startsWith(str(v)),
            EndsWith_2: (s, v) => str(s).endsWith(str(v)),
            IndexOf_2: (s, v) => str(s).indexOf(str(v)),
            LastIndexOf_2: (s, v) => str(s).lastIndexOf(str(v)),
            Replace_3: (s, a, b) => { if (str(a) === '') throw err('바꿀 문자열이 비어 있습니다.'); return str(s).split(a).join(b === null ? '' : b); },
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
            PadLeft_2: (s, w) => { if (w < 0) throw index(); return str(s).padStart(w); },
            PadRight_2: (s, w) => { if (w < 0) throw index(); return str(s).padEnd(w); },
            ToCharArray_1: (s) => str(s).split(''),
            FromChars_1: (cs) => list(cs).join(''),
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
        },
        ListLibrary: {
            New_0: (t) => newList(t, []),
            Add_2: (t, l, x) => { list(l).push(x); },
            AddRange_2: (t, l, xs) => { list(l); const copy = list(xs).slice(); for (const x of copy) l.push(x); },
            Insert_3: (t, l, i, x) => { if (i < 0 || i > list(l).length) throw index(); l.splice(i, 0, x); },
            RemoveAt_2: (t, l, i) => { if (i < 0 || i >= list(l).length) throw index(); l.splice(i, 1); },
            Remove_2: (t, l, x) => { const i = indexOf(t, list(l), x); if (i < 0) return false; l.splice(i, 1); return true; },
            Clear_1: (t, l) => { list(l).length = 0; },
            Contains_2: (t, l, x) => indexOf(t, list(l), x) >= 0,
            IndexOf_2: (t, l, x) => indexOf(t, list(l), x),
            Reverse_1: (t, l) => { list(l).reverse(); },
            Copy_1: (t, l) => newList(t, list(l).slice()),
            Concat_2: (t, a, b) => newList(t, list(a).concat(list(b))),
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
            Sort_2: (t, l, less) => sortInPlace(list(l), byLess(less)),
            ToArray_1: (t, l) => newList(t, list(l).slice()),
        },
        ArrayLibrary: {
            Range_1: (t, n) => newList(t, range(t, 0, n)),
            Range_2: (t, s, n) => newList(t, range(t, s, n)),
            New_1: (t, n) => { if (n < 0) throw overflow(); return newList(t, new Array(n).fill(t.def)); },
            Sort_1: (t, a) => sortInPlace(list(a), t.cmp),
            Sort_2: (t, a, less) => sortInPlace(list(a), byLess(less)),
            Reverse_1: (t, a) => { list(a).reverse(); },
            IndexOf_2: (t, a, x) => indexOf(t, list(a), x),
            ToList_1: (t, a) => newList(t, list(a).slice()),
        },
    };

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
    function importUnit(index, run) {
        if (c.executed.has(index))
            return;
        c.executed.add(index);
        const line = c.line, unit = c.unit;
        c.unit = index;
        run();
        c.line = line;
        c.unit = unit;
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
     * 프로그램을 실행. io: { write(text), readLine() → string|null, host: { '이름': 함수 }, callDepthLimit }.
     * 결과: { status: 'ok', value, text } 또는 { status: 'error'|'throw'|'limit', message, line, file, value }
     */
    function run(io, files, program, limit) {
        c.io = io;
        c.files = files;
        c.line = 0;
        c.unit = 0;
        c.depth = 0;
        c.limit = io.callDepthLimit || limit || 1000;
        c.executed = new Set([0]);
        ttls.length = 0;
        c.checks = 0;
        try {
            const value = program()();
            return { status: 'ok', value: plain(value), type: value instanceof JBox ? value.t.name : null, text: show(value) };
        }
        catch (e) {
            const f = failure(e);
            const file = c.files[f.junit] ?? null;
            const status = f.kind === 'thrown' ? 'throw' : f.kind === 'limit' ? 'limit' : f.kind === 'host' ? 'host' : 'error';
            return { status, message: f.message, line: f.jline, file, value: plain(f.value), error: f.native || f };
        }
    }

    return {
        c, L, T, show, showFloat, concat, concatStrings, objectEquals, i32, u32, i64, u64, cv, unwrap, unbox, unboxn, cast, toIndex,
        at, set, ch, floats, enter, slowTick, pushTtl, popTtl, isTtlOf, thrown, catchValue, box, boxn, plain, err, div0,
        importUnit, host, run, nullRef, JClass, nn, copy, slice, as, fset,
    };
})();
