#!/usr/bin/env python3
"""Tests for style_audit.py — fixture snippets paired with the violations they must (and must
not) produce. Pure-Python, no pytest. Run:  python3 Tools/test_style_audit.py

Each check is exercised in isolation: a snippet is fed to one rule's check function and the
violation lines are compared against expectations. Lifecycle types (normally a full tree scan)
are stubbed per test so the suite is hermetic and fast."""

import pathlib
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import style_audit as A  # noqa: E402

_results = {"pass": 0, "fail": 0}


def _violations(rule, snippet, *, path="Foo/Bar.cs", lifecycle=None):
    if lifecycle is not None:
        A._LIFECYCLE_TYPES = set(lifecycle)
    lines = snippet.splitlines(keepends=True)
    res = A.AuditResult()
    A.RULES[rule](A.SOURCE_ROOT / path, lines, res)
    return res


def expect_lines(label, rule, snippet, want_lines, **kw):
    # Only one check runs, so every violation came from it — no need to match the
    # registry key against the (sometimes different) Violation.rule string.
    res = _violations(rule, snippet, **kw)
    got = sorted(v.line for v in res.violations)
    _record(label, got, sorted(want_lines))


def _record(label, got, want):
    ok = got == want
    _results["pass" if ok else "fail"] += 1
    print(f"  [{'ok  ' if ok else 'FAIL'}] {label}")
    if not ok:
        print(f"          got={got}  want={want}")


# ── member-ordering ───────────────────────────────────────────────────────────

# Regression: a nested `readonly struct` must NOT be read as a readonly field after a property.
expect_lines("member-ordering: nested readonly struct is not a field", "member-ordering", """\
namespace N
{
    internal class Bus
    {
        private readonly int _x = 0;
        internal int X => _x;
        internal readonly struct Impact
        {
            internal readonly int A;
        }
    }
}
""", [])

expect_lines("member-ordering: mutable field before readonly is flagged", "member-ordering", """\
namespace N
{
    internal class C
    {
        private bool _active;
        private readonly int _count = 0;
    }
}
""", [6])

# A property declared after a method belongs in the top block — flag it.
expect_lines("member-ordering: property after a method is flagged", "member-ordering", """\
namespace N
{
    internal class C
    {
        private int _x;

        private void Foo() { }

        public int X => _x;
    }
}
""", [9])

# Constructors count too — properties must precede them: fields → properties → ctor → methods.
expect_lines("member-ordering: property after a constructor is flagged", "member-ordering", """\
namespace N
{
    internal class C
    {
        private readonly int _x;

        public C(int x)
        {
            _x = x;
        }

        public int X => _x;
    }
}
""", [12])

# A multi-line field initialiser whose continuation looks like a call (new(new Key(...))) must not be
# mistaken for a method that would flag the property below it.
expect_lines("member-ordering: multi-line initialiser is not a method", "member-ordering", """\
namespace N
{
    internal class C
    {
        private readonly Curve _c =
            new(new Key(0f, 0f), new Key(1f, 1f));

        public int X => 0;
    }
}
""", [])

# A property inside an #if branch below the class's methods is its own ordering context — allowed.
expect_lines("member-ordering: property in an #if branch below methods is allowed", "member-ordering", """\
namespace N
{
    internal class C
    {
        private int _x;

        public void Foo() { }

#if UNITY_EDITOR
        public int Editor => _x;
#endif
    }
}
""", [])

# ...but within that branch the rule still holds: a property after a method inside the #if is flagged.
expect_lines("member-ordering: property after a method inside an #if is flagged", "member-ordering", """\
namespace N
{
    internal class C
    {
        private int _x;

#if UNITY_EDITOR
        private void Foo() { }

        public int Editor => _x;
#endif
    }
}
""", [10])

# ── method-ordering ────────────────────────────────────────

expect_lines("method-ordering: lifecycle after method (MonoBehaviour)", "method-ordering", """\
namespace N
{
    internal class V
    {
        public void DoThing() { }
        private void Awake() { }
    }
}
""", [6], lifecycle={"V"})

expect_lines("method-ordering: correct order is clean", "method-ordering", """\
namespace N
{
    internal class V
    {
        private void Awake() { }
        private void Update() { }
        public void DoThing() { }
    }
}
""", [], lifecycle={"V"})

expect_lines("method-ordering: lifecycle call-order (Update before Awake)", "method-ordering", """\
namespace N
{
    internal class V
    {
        private void Update() { }
        private void Awake() { }
    }
}
""", [6], lifecycle={"V"})

# In a non-MonoBehaviour, Start()/Update() are plain methods, not lifecycle — so no flag.
expect_lines("method-ordering: Start() in plain class is not lifecycle", "method-ordering", """\
namespace N
{
    internal class Controller
    {
        public void DoThing() { }
        public void Start() { }
    }
}
""", [], lifecycle=set())

expect_lines("method-ordering: constructor after method is flagged", "method-ordering", """\
namespace N
{
    internal class C
    {
        public void DoThing() { }
        public C() { }
    }
}
""", [6], lifecycle=set())

# ── braces / namespace ──────────────────

expect_lines("braces-required: braceless if", "braces", """\
namespace N
{
    internal class C
    {
        private void M()
        {
            if (true)
                return;
        }
    }
}
""", [7])

expect_lines("namespace: mismatch flagged", "namespace", """\
namespace Wrong.Namespace
{
    internal class C
    {
    }
}
""", [1], path="Foo/Bar.cs")

# Comment/string stripping: a SetTrigger mentioned only in a comment must NOT flag.

# A brace inside a string initializer must not corrupt member-ordering's brace depth — without
# the code-view the "}" would close the class early and the readonly-after-mutable goes unseen.
expect_lines("member-ordering: brace in string doesn't corrupt depth", "member-ordering", """\
namespace N
{
    internal class C
    {
        private readonly string _x = "}";
        private bool _active;
        private readonly int _y = 0;
    }
}
""", [7])

# ── cognitive complexity ──────────────────────────────────────────────────────


def _cc_tests():
    # while(+1) > for(+1+1) > if(+1+2): nested breaks accrue the nesting depth.
    body = [
        "while (a)\n", "{\n",
        "    for (var i = 0; i < n; i++)\n", "    {\n",
        "        if (x)\n", "        {\n",
        "            Do();\n",
        "        }\n", "    }\n", "}\n",
    ]
    _record("cognitive score: nested while>for>if == 6", A._cognitive_score(body), 6)
    # flat sequence of three ifs: +1 each, no nesting term.
    flat = ["if (a)\n", "{\n", "}\n", "if (b)\n", "{\n", "}\n", "if (c)\n", "{\n", "}\n"]
    _record("cognitive score: three flat ifs == 3", A._cognitive_score(flat), 3)
    # boolean operators add one each.
    _record("cognitive score: && and || count", A._cognitive_score(["if (a && b || c)\n", "{\n", "}\n"]), 3)


# ── fixers (shared predicates: fix output must pass the matching check) ────────

# ── cross-assembly helpers ────────────────────────────────────────────────────


def _helper_tests():
    _cc_tests()
    # _code_view preserves line count and blanks string contents.
    sample = ['class C\n', '{\n', '    /* a\n', '       b */\n',
              '    var s = @"x{\n', '    y}";\n', '}\n']
    _record("code_view preserves line count", len(A._code_view(sample)), len(sample))
    _record("code_view blanks string quotes", '"' in "".join(A._code_view(sample)), False)


def main():
    print("style_audit tests\n")
    _helper_tests()
    print(f"\n  {_results['pass']} passed, {_results['fail']} failed")


    sys.exit(1 if _results["fail"] else 0)


if __name__ == "__main__":
    main()
