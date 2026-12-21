using System.Collections.Generic;
using DeveloperTools.Tools;
using DeveloperTools.Tools.Formatting;
using Xunit;

namespace DeveloperTools.Tests;

public class CFamilyFormatterTests
{
    static FormatResult Run(string code, CLanguage lang, string indent = "    ", string newLine = "\n") =>
        new CFamilyFormatter(lang).Format(code, new FormatOptions(indent, newLine));

    static string F(string code, CLanguage lang, string indent = "    ")
    {
        var r = Run(code, lang, indent);
        Assert.True(r.IsOk, r.Error);
        return r.Text!;
    }

    // ---- Well-formatted samples (each must come out unchanged) ----

    const string CSharpFileScoped = """"
        using System;
        using System.Linq;
        using System.Threading.Tasks;

        namespace Demo.Inner;

        public class Sample
        {
            #region Fields
            private readonly int _count;
            #endregion

            public Sample(int count)
            {
                _count = count;
            }

            public string Describe(int value)
            {
                switch (value)
                {
                    case 0:
                        return "zero";
                    case 1:
                    {
                        var s = $"one {value}";
                        return s;
                    }
                    default:
                        break;
                }

                if (value < 0)
                    throw new ArgumentOutOfRangeException(nameof(value));
                else if (value > 100)
                    return "big";

                var items = Enumerable.Range(0, _count)
                    .Where(x => x % 2 == 0)
                    .Select(x => x * 2)
                    .ToList();

                var total = Compute(items.Count,
                                    value,
                                    _count);

                Task.Run(() =>
                {
                    Console.WriteLine(total);
                });

                var raw = """
                      odd
                    indentation
                        here
                    """;
                var verbatim = @"a
          b";
                var label = $"{(total > 1 ? "many" : "one")} items";
                return raw + verbatim + label + $"{total}";
            }

            private static int Compute(int a, int b, int c) => a + b + c;
        }

        """";

    const string CSharpBlockNamespace = """
        namespace Demo
        {
            public interface IShape
            {
                double Area { get; }
            }

            /// <summary>A circle.</summary>
            public sealed class Circle : IShape
            {
                private static readonly object Sync = new();

                public Circle(double radius) => Radius = radius;

                public double Radius { get; }

                public double Area => Math.PI * Radius * Radius;

                public static int Count { get; private set; }

                public override string ToString() =>
                    $"Circle({Radius:F2})";

                public static Circle Parse(string text)
                {
                    var parts = text.Split(',',
                        StringSplitOptions.RemoveEmptyEntries);
                    lock (Sync)
                        Count++;
                    // Only the first part matters.
                    return new Circle(double.Parse(parts[0]));
                }
            }
        }

        """;

    const string Cpp = """
        #include <iostream>
        #include <string>

        #define SQUARE(x) \
            ((x) * (x))

        namespace demo {

        class Widget {
        public:
            explicit Widget(int size) : size_(size) {}

            int area() const {
                return SQUARE(size_);
            }

        private:
            int size_;
        };

        template <typename T>
        T twice(T v) {
            return v * 2;
        }

        std::string banner() {
            return R"x(  y
         raw  )x";
        }

        }  // namespace demo

        int main() {
            demo::Widget w(3);
            long big = 1'000'000;
            char open = '{';
            switch (w.area()) {
                case 9:
                    std::cout << "nine" << std::endl;
                    break;
                default:
                    break;
            }
            if (big > 0 &&
                open == '{') {
                return 1;
            }
            return 0;
        }

        """;

    const string Java = """"
        package demo;

        import java.util.List;

        public class Greeter
                implements Runnable {
            private final List<String> names;

            public Greeter(List<String> names) {
                this.names = names;
            }

            /**
             * Prints every name.
             */
            @Override
            public void run() {
                String joined = names.stream()
                        .map(String::toUpperCase)
                        .reduce("", (a, b) -> a + b);
                switch (joined.length()) {
                    case 0:
                        System.out.println("empty");
                        break;
                    default:
                        System.out.println(joined);
                }
                for (String name : names)
                    System.out.println(name);
                String block = """
                    Hello,
                      world
                    """;
                char c = '}';
            }
        }

        """";

    const string JavaScript = """
        import { readFile } from "node:fs/promises";

        const config = {
          name: "demo",
          tags: ["a", "b"],
        };

        function greet(name) {
          const message = `Hello ${name},
          welcome ${config.tags.map((t) => `#${t}`).join(" ")}`;
          return message;
        }

        foo(function () {
          bar();
        });

        readFile("x.txt", "utf8")
          .then((text) => {
            console.log(text.replace(/"/g, "'"));
          })
          .catch((err) => console.error(err));

        switch (config.name) {
          case "demo":
            greet("x");
            break;
          default:
            break;
        }

        const total =
          config.tags.length +
          1;

        export default {
          total,
          isBig: total > 10 ? "yes" : "no",
        };

        """;

    const string TypeScript = """
        interface User {
          id: number;
          name?: string;
        }

        type Handler = (value: string) => void;

        export class UserService<T extends User> {
          private readonly users: T[] = [];

          constructor(private readonly prefix: string) {}

          add(user: T): void {
            this.users.push(user);
          }

          find(id: number): T | undefined {
            return this.users.find(
              (u) => u.id === id && u.name !== undefined,
            );
          }

          async load(url: string): Promise<T[]> {
            const response = await fetch(url, {
              method: "GET",
              headers: { Accept: "application/json" },
            });
            return (await response.json()) as T[];
          }
        }

        enum Color {
          Red = "RED",
          Green = "GREEN",
        }

        """;

    const string Kotlin = """"
        package demo

        data class Point(val x: Int, val y: Int)

        fun describe(value: Any): String =
            when (value) {
                is Int -> "int $value"
                is String -> {
                    val upper = value.uppercase()
                    "string ${upper.length}"
                }
                else -> "other"
            }

        fun main() {
            val text = """
                |Hello
                |  world
            """.trimMargin()
            val points = listOf(Point(1, 2), Point(3, 4))
            points
                .filter { it.x > 0 }
                .forEach { p ->
                    println(p)
                }
            val c = '"'
            if (points.isEmpty())
                println("none")
        }

        """";

    static readonly string Go = string.Join("\n",
        "package main",
        "",
        "import (",
        "\t\"fmt\"",
        "\t\"strings\"",
        ")",
        "",
        "type Point struct {",
        "\tX, Y int",
        "}",
        "",
        "func (p Point) String() string {",
        "\treturn fmt.Sprintf(\"(%d, %d)\", p.X, p.Y)",
        "}",
        "",
        "func main() {",
        "\ts := `raw",
        "  string`",
        "\tr := 'x'",
        "\tswitch len(s) {",
        "\tcase 1:",
        "\t\tfmt.Println(\"one\")",
        "\tdefault:",
        "\t\tfmt.Println(strings.ToUpper(s), r)",
        "\t}",
        "\tfor i := 0; i < 3; i++ {",
        "\t\tif i%2 == 0 &&",
        "\t\t\ti > 0 {",
        "\t\t\tcontinue",
        "\t\t}",
        "\t}",
        "\ttotal := 1 +",
        "\t\t2",
        "\tfmt.Println(total)",
        "}",
        "");

    const string Rust = """
        use std::collections::HashMap;

        #[derive(Debug, Clone)]
        struct Item<'a> {
            name: &'a str,
            count: u32,
        }

        impl<'a> Item<'a> {
            fn new(name: &'a str) -> Self {
                Self { name, count: 0 }
            }
        }

        fn main() {
            let raw = r#"He said "hi"
          and left"#;
            let c = '{';
            let mut map: HashMap<&str, u32> = HashMap::new();
            map.insert("a", 1);
            let total: u32 = (1..10)
                .filter(|x| x % 2 == 0)
                .map(|x| {
                    let y = x * 2;
                    y + 1
                })
                .sum();
            match total {
                0 => println!("zero"),
                n if n > 10 => {
                    println!("big {}", n);
                }
                _ => {}
            }
            'outer: loop {
                break 'outer;
            }
        }

        """;

    const string Swift = """"
        import Foundation

        struct Point {
            var x: Double
            var y: Double

            func distance(to other: Point) -> Double {
                let dx = x - other.x
                let dy = y - other.y
                return (dx * dx + dy * dy).squareRoot()
            }
        }

        func describe(_ value: Int) -> String {
            switch value {
            case 0:
                return "zero"
            case 1...9:
                return "small \(value)"
            default:
                return "big"
            }
        }

        let message = """
            Hello,
              world
            """
        let numbers = [1, 2, 3]
            .map { $0 * 2 }
            .filter { $0 > 2 }
        #if DEBUG
        print(message, numbers)
        #endif

        """";

    const string Dart = """
        import 'package:flutter/material.dart';

        class Counter extends StatelessWidget {
          const Counter({super.key, required this.count});

          final int count;

          @override
          Widget build(BuildContext context) {
            return Column(
              children: [
                Text('Count: $count'),
                Text("Double: ${count * 2}"),
              ],
            );
          }
        }

        String describe(int n) {
          switch (n) {
            case 0:
              return 'zero';
            default:
              return '''many
          lines''';
          }
        }

        final dir = r'C:\';

        """;

    static IEnumerable<(string Code, CLanguage Lang, string Indent)> WellFormatted()
    {
        yield return (CSharpFileScoped, CLanguage.CSharp, "    ");
        yield return (CSharpBlockNamespace, CLanguage.CSharp, "    ");
        yield return (Cpp, CLanguage.Cpp, "    ");
        yield return (Java, CLanguage.Java, "    ");
        yield return (JavaScript, CLanguage.JavaScript, "  ");
        yield return (TypeScript, CLanguage.TypeScript, "  ");
        yield return (Kotlin, CLanguage.Kotlin, "    ");
        yield return (Go, CLanguage.Go, "\t");
        yield return (Rust, CLanguage.Rust, "    ");
        yield return (Swift, CLanguage.Swift, "    ");
        yield return (Dart, CLanguage.Dart, "  ");
    }

    // The samples are raw string literals, so their line endings follow the checkout (CRLF with
    // core.autocrlf on Windows). F formats with "\n", so compare the LF form of each sample.
    static void Unchanged(string code, CLanguage lang, string indent = "    ")
    {
        var lf = code.ReplaceLineEndings("\n");
        Assert.Equal(lf, F(lf, lang, indent));
    }

    [Fact]
    public void Unchanged_well_formatted_csharp()
    {
        Unchanged(CSharpFileScoped, CLanguage.CSharp);
        Unchanged(CSharpBlockNamespace, CLanguage.CSharp);
    }

    [Fact]
    public void Unchanged_well_formatted_cpp() => Unchanged(Cpp, CLanguage.Cpp);

    [Fact]
    public void Unchanged_well_formatted_java() => Unchanged(Java, CLanguage.Java);

    [Fact]
    public void Unchanged_well_formatted_js() => Unchanged(JavaScript, CLanguage.JavaScript, "  ");

    [Fact]
    public void Unchanged_well_formatted_ts() => Unchanged(TypeScript, CLanguage.TypeScript, "  ");

    [Fact]
    public void Unchanged_well_formatted_kotlin() => Unchanged(Kotlin, CLanguage.Kotlin);

    [Fact]
    public void Unchanged_well_formatted_go() => Unchanged(Go, CLanguage.Go, "\t");

    [Fact]
    public void Unchanged_well_formatted_rust() => Unchanged(Rust, CLanguage.Rust);

    [Fact]
    public void Unchanged_well_formatted_swift() => Unchanged(Swift, CLanguage.Swift);

    [Fact]
    public void Unchanged_well_formatted_dart() => Unchanged(Dart, CLanguage.Dart, "  ");

    // Constructs found in real code (this repo, libc++, compiler-rt, musl, npm packages) that must stay as written.
    public static IEnumerable<object[]> CommonVariants() =>
    [
        // Aligned continuations: under the first operand, under `??`, under `?`.
        ["class A\n{\n    bool M()\n    {\n        var hidden = a.Y < b.Y ||\n                     a.X > b.Right;\n        var folder = Selected?.Path\n                     ?? Current\n                     ?? Fallback;\n        return x ? F(1)\n                 : F(2);\n    }\n}\n", CLanguage.CSharp, "    "],
        // Nested ternaries, IntelliJ-style double continuation, ternary `:` ending a line.
        ["class A\n{\n    string M() =>\n        isBinary\n            ? \"b\"\n            : readOnly\n                ? \"r\"\n                : null;\n\n    static string? P =>\n        IsWindows() ? \".zip\" :\n        IsLinux() ? \".tar.gz\" : null;\n}\n", CLanguage.CSharp, "    "],
        // `= [` collection on its own line, VS-style braces under `case`, stacked `await using`, `or` patterns.
        ["class A\n{\n    static readonly string[] Names =\n    [\n        \"a\",\n    ];\n\n    async Task M(int x)\n    {\n        switch (x)\n        {\n            case 1:\n                {\n                    break;\n                }\n        }\n        await using (var a = A())\n        await using (var b = B())\n            await a.CopyToAsync(b);\n    }\n\n    static bool P(string s) =>\n        s is \"a\" or \"b\"\n            or \"c\";\n}\n", CLanguage.CSharp, "    "],
        // A brace aligned inside parentheses, a one-line initializer one level in.
        ["class A\n{\n    void M()\n    {\n        foreach (var p in new[]\n                 {\n                     1, 2,\n                 })\n            Use(p);\n        var set = new HashSet<string>(Comparer)\n            { \"a\", \"b\" };\n    }\n}\n", CLanguage.CSharp, "    "],
        // clang-format: braced list at +4, constructor initializers aligned, lambda with aligned parameters, goto label.
        ["static const int primes[] = {\n    2, 3, 5,\n    7, 11};\n\nWidget::Widget(int a, int b)\n    : base_(a,\n            b),\n      size_(b) {\n  init();\n}\n\nvoid f() {\n  map.forEach(\n      [&](const Map<Key,\n                    Value>::value_type &kv) -> bool {\n        use(kv);\n        return true;\n      });\n}\n", CLanguage.Cpp, "  "],
        ["int f(void)\n{\n\tif (x) goto out;\n\treturn 0;\nout:\n\treturn 1;\n}\n", CLanguage.C, "\t"],
        // IntelliJ's continuation indent inside an annotation array; a Rust closure's parameters aligned after `|`.
        ["@SuppressWarnings({\n        \"a\",\n        \"b\"\n})\nclass A {\n}\n", CLanguage.Java, "    "],
        ["let f = |a: i32,\n         b: i32| a + b;\n", CLanguage.Rust, "    "],
        // An object literal aligned inside an argument list (old-school JS).
        ["fn(chunk, { source: this.source,\n            line: this.line });\nvar s = a ?\n  b : c;\n", CLanguage.JavaScript, "  "],
    ];

    [Theory]
    [MemberData(nameof(CommonVariants))]
    public void Unchanged_common_variants(string code, CLanguage lang, string indent)
    {
        Assert.Equal(code, F(code, lang, indent));
        Assert.True(FormatCore.OnlyWhitespaceChanged(code, F(code, lang, indent == "\t" ? "  " : "\t")));
    }

    [Fact]
    public void Aligned_continuation_that_aligns_with_nothing_is_fixed() =>
        Assert.Equal("var x = a\n    + b;\n", F("var x = a\n                 + b;\n", CLanguage.CSharp));

    // ---- Review round 2 ----

    [Fact]
    public void Constructor_initializer_lists_keep_clang_format_alignment()
    {
        const string twoSpaces = "Widget::Widget(int a, int b, int c)\n    : a_(a),\n      b_(b),\n      c_(c) {\n  init();\n}\n";
        Assert.Equal(twoSpaces, F(twoSpaces, CLanguage.Cpp, "  "));
        const string fourSpacesAllman = "Widget::Widget(int a, int b, int c)\n    : a_(a),\n      b_(b),\n      c_(c)\n{\n    init();\n}\n";
        Assert.Equal(fourSpacesAllman, F(fourSpacesAllman, CLanguage.Cpp));
        // Flat input: initializers line up after the colon, never left of it.
        Assert.Equal(fourSpacesAllman, F("Widget::Widget(int a, int b, int c)\n: a_(a),\nb_(b),\nc_(c)\n{\ninit();\n}\n", CLanguage.Cpp));
        Assert.Equal(twoSpaces, F("Widget::Widget(int a, int b, int c)\n    : a_(a),\nb_(b),\nc_(c) {\ninit();\n}\n", CLanguage.Cpp, "  "));
    }

    [Fact]
    public void Switch_expression_arm_after_a_multi_line_pattern_is_not_a_list_item()
    {
        const string cs = "static string D(string? l) => l switch\n{\n    \"go\" => \"\\t\",\n    \"js\" or \"mjs\"\n        or \"ts\" => \"  \",\n    _ => \"    \"\n};\n";
        Assert.Equal(cs, F(cs, CLanguage.CSharp));
        const string ternary = "var p = k switch\n{\n    1 => a ? b\n        : c,\n    _ => d\n};\n";
        Assert.Equal(ternary, F(ternary, CLanguage.CSharp));
    }

    // ---- Review round 1 ----

    [Fact]
    public void Regex_literals_inside_template_holes_and_after_headers_are_not_divisions()
    {
        Assert.True(Run("const s = `a ${x.replace(/\"/g, '\\\\\"')} b`;\n", CLanguage.JavaScript).IsOk);
        Assert.True(Run("const s = `${x.replace(/\\(/g, \"\")}`;\n", CLanguage.JavaScript).IsOk);
        Assert.True(Run("const s = `${a.replace(/}/g, \"\")}`;\n", CLanguage.JavaScript).IsOk);
        Assert.True(Run("if (x) /[\"{]/.test(y);\n", CLanguage.JavaScript).IsOk);
        Assert.True(Run("function f() {\n}\n/[\"{]/.test(y);\n", CLanguage.JavaScript).IsOk);
        // TS non-null `!` then a division, not a regex.
        Assert.True(Run("const h = arr.length! / 2; const s = \"/\";\n", CLanguage.TypeScript).IsOk);
        Assert.True(Run("const h = (a + b) / 2; const s = \"/\";\n", CLanguage.JavaScript).IsOk);
    }

    [Fact]
    public void Brackets_opened_after_a_multi_line_string_indent_from_the_strings_line()
    {
        const string js = "function f() {\n  return `a\nb`.split(\"\\n\").map((x) => {\n    return x;\n  });\n}\n";
        Assert.Equal(js, F(js, CLanguage.JavaScript, "  "));
        const string cs = "class A\n{\n    void M()\n    {\n        Use(\"\"\"\n            x\n            \"\"\", () =>\n        {\n            Go();\n        });\n    }\n}\n";
        Assert.Equal(cs, F(cs, CLanguage.CSharp));
        Assert.Equal(cs, F(cs.Replace("        {\n            Go();\n        });", "{\nGo();\n});"), CLanguage.CSharp));
    }

    [Fact]
    public void Fixes_continuation_aligned_to_nothing_meaningful()
    {
        Assert.Equal("var x = a +\n    b;\n", F("var x = a +\n                b;\n", CLanguage.CSharp));
        Assert.Equal("var result = source\n    .Where(x => x)\n    .ToList();\n",
            F("var result = source\n        .Where(x => x)\n        .ToList();\n", CLanguage.CSharp));
    }

    [Fact]
    public void Fixes_over_indented_object_literal_member() =>
        Assert.Equal("const config = {\n  name: 1\n};\n", F("const config = {\n      name: 1\n};\n", CLanguage.JavaScript, "  "));

    [Fact]
    public void Fixes_over_indented_case_block_body() =>
        Assert.Equal("switch (x)\n{\n    case 1: {\n        Foo();\n        break;\n    }\n}\n",
            F("switch (x)\n{\n    case 1: {\n                Foo();\n        break;\n    }\n}\n", CLanguage.CSharp));

    [Fact]
    public void Go_labels_sit_one_level_left_of_their_statement()
    {
        const string go = "func f() {\nouter:\n\tfor {\n\t\tbreak outer\n\t}\n}\n";
        Assert.Equal(go, F(go, CLanguage.Go, "\t"));
        Assert.Equal(go, F("func f() {\n\touter:\n\tfor {\n\t\tbreak outer\n\t}\n}\n", CLanguage.Go, "\t"));
    }

    [Fact]
    public void Kotlin_if_else_expression_bodies_are_indented()
    {
        const string kt = "val x = if (a)\n    b\nelse\n    c\n\nfun f(): Int {\n    return if (a)\n        1\n    else\n        2\n}\n";
        Assert.Equal(kt, F(kt, CLanguage.Kotlin));
        Assert.Equal(kt, F(kt.Replace("    b\n", "b\n"), CLanguage.Kotlin));
    }

    [Fact]
    public void Multi_line_type_parameter_lists_are_indented_like_parentheses()
    {
        const string ts = "function f<\n  T,\n  U,\n>(a: T): U {\n  return a as unknown as U;\n}\n";
        Assert.Equal(ts, F(ts, CLanguage.TypeScript, "  "));
        Assert.Equal(ts, F("function f<\nT,\nU,\n>(a: T): U {\nreturn a as unknown as U;\n}\n", CLanguage.TypeScript, "  "));
        // A comparison that ends a line is not a type list.
        Assert.Equal("if (a <\n    b) {\n    c();\n}\n", F("if (a <\n    b) {\n    c();\n}\n", CLanguage.CSharp));
    }

    // ---- Fixes ----

    const string FlatCSharp = "class A\n{\nvoid M()\n{\nif (x)\ny();\n}\n}\n";

    [Fact]
    public void Fixes_flat_csharp() =>
        Assert.Equal("class A\n{\n    void M()\n    {\n        if (x)\n            y();\n    }\n}\n",
            F(FlatCSharp, CLanguage.CSharp));

    const string OverIndented = "class A\n{\n        int x;\n            void M()\n  {\n                  Foo();\n         }\n}\n";

    [Fact]
    public void Fixes_over_indented_lines() =>
        Assert.Equal("class A\n{\n    int x;\n    void M()\n    {\n        Foo();\n    }\n}\n",
            F(OverIndented, CLanguage.CSharp));

    [Fact]
    public void Fixes_flat_switch_case_bodies() =>
        Assert.Equal("switch (x) {\n    case 1:\n        a();\n        break;\n    default:\n        b();\n}\n",
            F("switch (x) {\ncase 1:\na();\nbreak;\ndefault:\nb();\n}\n", CLanguage.Java));

    [Fact]
    public void Go_and_swift_case_labels_sit_at_switch_level()
    {
        Assert.Equal("switch x {\ncase 1:\n\ta()\ndefault:\n\tb()\n}\n",
            F("switch x {\n  case 1:\n      a()\n  default:\n  b()\n}\n", CLanguage.Go, "\t"));
        Assert.Equal("switch x {\ncase 1:\n    a()\n}\n", F("switch x {\n    case 1:\n        a()\n}\n", CLanguage.Swift));
    }

    [Fact]
    public void Fixes_cpp_namespace_and_access_labels() =>
        Assert.Equal("namespace a {\nclass B {\npublic:\n    void f();\n};\n}\n",
            F("namespace a {\nclass B {\n        public:\n        void f();\n  };\n}\n", CLanguage.Cpp));

    [Fact]
    public void Cpp_keeps_the_files_choice_for_namespace_contents_case_labels_and_access_offset()
    {
        // Visual Studio indents namespace contents; clang-format's LLVM default puts case labels at the switch's
        // level; Google style puts access labels one space in.
        const string vs = "namespace a {\n    void f();\n}\n";
        Assert.Equal(vs, F(vs, CLanguage.Cpp));
        const string llvm = "int f(int x) {\n  switch (x) {\n  case 1:\n    return 2;\n  default:\n    return 0;\n  }\n}\n";
        Assert.Equal(llvm, F(llvm, CLanguage.Cpp, "  "));
        const string google = "class A {\n public:\n  int x;\n\n private:\n  int y;\n};\n";
        Assert.Equal(google, F(google, CLanguage.Cpp, "  "));
        // Flat input gets clang-format's defaults.
        Assert.Equal("switch (x) {\ncase 1:\n    a();\n}\n", F("switch (x) {\ncase 1:\na();\n}\n", CLanguage.C));
    }

    [Fact]
    public void Fixes_method_chain_to_one_extra_level() =>
        Assert.Equal("var q = items\n    .Where(x => x)\n    .ToList();\n",
            F("var q = items\n.Where(x => x)\n.ToList();\n", CLanguage.CSharp));

    const string CloserInput = "foo(() => {\n  bar();\n    });\n";

    [Fact]
    public void Closer_takes_opener_level() =>
        Assert.Equal("foo(() => {\n    bar();\n});\n", F(CloserInput, CLanguage.JavaScript));

    const string TwoOpeners = "foo(function () {\nbar();\n});\n";

    [Fact]
    public void Two_openers_on_one_line_indent_once()
    {
        Assert.Equal("foo(function () {\n  bar();\n});\n", F(TwoOpeners, CLanguage.JavaScript, "  "));
        Assert.Equal("a(b(c(\n    x)));\n", F("a(b(c(\nx)));\n", CLanguage.CSharp));
    }

    const string StarComment = "class A\n{\n/**\n   * a\n   */\nvoid M() { }\n}\n";

    [Fact]
    public void Block_comment_star_lines_realigned()
    {
        Assert.Equal("/**\n * a\n */", F("    /**\n * a\n */", CLanguage.CSharp));
        Assert.Equal("class A\n{\n    /**\n     * a\n     */\n    void M() { }\n}\n", F(StarComment, CLanguage.CSharp));
    }

    [Fact]
    public void Block_comment_lines_without_star_are_kept() =>
        Assert.Equal("class A\n{\n    /*\n  keep\n    */\n}\n", F("class A\n{\n/*\n  keep\n    */\n}\n", CLanguage.CSharp));

    [Fact]
    public void Comment_line_takes_the_indent_of_the_next_line() =>
        Assert.Equal("var q = items\n    // positive only\n    .Where(x => x > 0);\nvoid M()\n{\n    x();\n    // done\n}\n",
            F("var q = items\n// positive only\n.Where(x => x > 0);\nvoid M()\n{\nx();\n// done\n}\n", CLanguage.CSharp));

    [Fact]
    public void Aligned_arguments_move_with_their_statement() =>
        Assert.Equal("class A\n{\n    void M()\n    {\n        var t = Compute(1,\n                        2);\n    }\n}\n",
            F("class A\n{\nvoid M()\n{\nvar t = Compute(1,\n                2);\n}\n}\n", CLanguage.CSharp));

    [Fact]
    public void Preprocessor_and_macro_continuation_lines_are_kept() =>
        Assert.Equal("void f() {\n      #if X\n    a();\n#define M(x) \\\n  (x)\n}\n",
            F("void f() {\n      #if X\na();\n#define M(x) \\\n  (x)\n}\n", CLanguage.C));

    [Fact]
    public void Raw_string_keeps_trailing_whitespace_inside()
    {
        var input = "class A\n{\nstring S = \"\"\"\n    a   \n\n\n    \"\"\";   \n}\n";
        Assert.Equal("class A\n{\n    string S = \"\"\"\n    a   \n\n\n    \"\"\";\n}\n", F(input, CLanguage.CSharp));
    }

    [Fact]
    public void Template_literal_lines_are_kept() =>
        Assert.Equal("function f() {\n  return `a\n      b ${x}\n`;\n}\n", F("function f() {\nreturn `a\n      b ${x}\n`;\n}\n", CLanguage.TypeScript, "  "));

    [Fact]
    public void Uses_requested_newline_and_keeps_final_newline_state()
    {
        Assert.Equal("{\r\n\tx;\r\n}\r\n", Run("{\r\nx;\r\n}\r\n", CLanguage.C, "\t", "\r\n").Text);
        Assert.Equal("{\n  x;\n}", Run("{\nx;\n}", CLanguage.JavaScript, "  ").Text);
    }

    // ---- Refusals ----

    [Fact]
    public void Unbalanced_brace_fails_with_line()
    {
        var r = Run("class A {\n  void M() {\n}", CLanguage.CSharp);
        Assert.False(r.IsOk);
        Assert.Equal(1, r.Line);
        Assert.Contains("{", r.Error);
    }

    [Fact]
    public void Unexpected_closer_fails_with_line()
    {
        var r = Run("void M() {\n}\n}\n", CLanguage.Java);
        Assert.False(r.IsOk);
        Assert.Equal(3, r.Line);
    }

    [Fact]
    public void Unterminated_string_fails()
    {
        var r = Run("class A {\n  string s = \"abc;\n}\n", CLanguage.CSharp);
        Assert.False(r.IsOk);
        Assert.Equal(2, r.Line);
        Assert.False(Run("x = 'abc\n", CLanguage.JavaScript).IsOk);
        Assert.False(Run("val s = \"\"\"abc\n", CLanguage.Kotlin).IsOk);
    }

    [Fact]
    public void Unterminated_comment_fails()
    {
        var r = Run("int x;\n/* open\n", CLanguage.C);
        Assert.False(r.IsOk);
        Assert.Equal(2, r.Line);
    }

    [Fact]
    public void Brackets_inside_strings_comments_and_chars_are_ignored()
    {
        Assert.True(Run("var s = \"{\"; // }\nchar c = '(';\n/* [ */\nvar t = $\"{(a ? \"}\" : \"{\")}\";\n", CLanguage.CSharp).IsOk);
        Assert.True(Run("const r = /[\"{]/g;\nconst s = `${a ? `}` : \"{\"}`;\n", CLanguage.JavaScript).IsOk);
        Assert.True(Run("fn f<'a>(x: &'a str) -> char { '}' }\nlet s = br#\"}\"#;\n", CLanguage.Rust).IsOk);
        Assert.True(Run("auto s = R\"d(})\")d\";\nint n = 1'000;\n", CLanguage.Cpp).IsOk);
        Assert.True(Run("let s = #\"}\"#\nlet t = \"\\(f(\"}\"))\"\n", CLanguage.Swift).IsOk);
        Assert.True(Run("s := `}`\n", CLanguage.Go).IsOk);
    }

    // ---- Safety ----

    [Fact]
    public void Output_passes_whitespace_check()
    {
        var inputs = new List<(string, CLanguage, string)>(WellFormatted())
        {
            (FlatCSharp, CLanguage.CSharp, "    "),
            (OverIndented, CLanguage.CSharp, "    "),
            (CloserInput, CLanguage.JavaScript, "    "),
            (TwoOpeners, CLanguage.JavaScript, "  "),
            (StarComment, CLanguage.CSharp, "    "),
        };
        foreach (var (code, lang, indent) in inputs)
        {
            Assert.True(FormatCore.OnlyWhitespaceChanged(code, F(code, lang, indent)));
            // Re-indenting with another unit changes whitespace only, too.
            Assert.True(FormatCore.OnlyWhitespaceChanged(code, F(code, lang, indent == "\t" ? "  " : "\t")));
        }
    }

    // ---- Registration ----

    [Theory]
    [InlineData("a.cs"), InlineData("a.c"), InlineData("a.h"), InlineData("a.cpp"), InlineData("a.hpp"), InlineData("a.cc")]
    [InlineData("a.java"), InlineData("a.js"), InlineData("a.mjs"), InlineData("a.cjs"), InlineData("a.ts"), InlineData("a.kt")]
    [InlineData("a.go"), InlineData("a.rs"), InlineData("a.swift"), InlineData("a.dart")]
    public void Every_c_family_extension_reaches_the_formatter(string path) =>
        Assert.IsType<CFamilyFormatter>(Formatters.BuiltInFor(FileKinds.LanguageOf(path), FileKinds.KindOf(path)));

    [Theory]
    [InlineData("javascript"), InlineData("typescript"), InlineData("rust"), InlineData("c++")]
    public void Language_names_reach_the_formatter(string language) =>
        Assert.IsType<CFamilyFormatter>(Formatters.BuiltInFor(language, FileKind.Text));

    [Theory]
    [InlineData("a.jsx"), InlineData("a.tsx"), InlineData("a.py")]
    public void Jsx_tsx_and_others_have_no_c_family_formatter(string path) =>
        Assert.Null(Formatters.BuiltInFor(FileKinds.LanguageOf(path), FileKinds.KindOf(path)));

    // ---- Braceless if / else nesting (final review I5) ----

    [Fact]
    public void Nested_braceless_else_binds_to_the_inner_if()
    {
        const string code = "void M()\n{\n    if (a)\n        if (b)\n            X();\n        else\n            Y();\n}\n";
        Assert.Equal(code, F(code, CLanguage.CSharp));
    }

    [Fact]
    public void Nested_braceless_else_is_moved_to_the_inner_if()
    {
        const string wrong = "void M()\n{\n    if (a)\n        if (b)\n            X();\n    else\n        Y();\n}\n";
        const string right = "void M()\n{\n    if (a)\n        if (b)\n            X();\n        else\n            Y();\n}\n";
        Assert.Equal(right, F(wrong, CLanguage.CSharp));
    }

    [Fact]
    public void Nested_braceless_else_in_the_top_level_example_is_unchanged()
    {
        const string code = "if (a)\n    if (b)\n        X();\n    else\n        Y();\n";
        Assert.Equal(code, F(code, CLanguage.C));
    }

    [Fact]
    public void Braceless_for_if_else_if_chain_is_unchanged()
    {
        const string code = "void M()\n{\n    for (var k = 0; k < n; k++)\n        if (t[k].IsPunct('('))\n            depth++;\n        else if (t[k].IsPunct(')'))\n            depth = Math.Max(0, depth - 1);\n}\n";
        Assert.Equal(code, F(code, CLanguage.CSharp));
    }

    [Fact]
    public void Else_of_the_outer_braceless_if_after_a_nested_pair_stays_at_the_outer_level()
    {
        const string code = "void M()\n{\n    if (a)\n        if (b)\n            X();\n        else\n            Y();\n    else\n        Z();\n}\n";
        Assert.Equal(code, F(code, CLanguage.CSharp));
    }

    [Fact]
    public void Braceless_else_chain_inside_a_braceless_while_is_unchanged()
    {
        const string code = "void M()\n{\n    while (c)\n        if (a)\n            X();\n        else if (b)\n            Y();\n        else\n            Z();\n}\n";
        Assert.Equal(code, F(code, CLanguage.CSharp));
    }

    [Fact]
    public void Nested_blocks_under_a_braceless_if_keep_their_else_at_the_inner_level()
    {
        const string allman = "void M()\n{\n    if (a)\n        if (b)\n        {\n            X();\n        }\n        else\n        {\n            Y();\n        }\n}\n";
        const string kr = "void M()\n{\n    if (a)\n        if (b) {\n            X();\n        } else {\n            Y();\n        }\n}\n";
        Assert.Equal(allman, F(allman, CLanguage.CSharp));
        Assert.Equal(kr, F(kr, CLanguage.CSharp));
    }
}
