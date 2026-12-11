using CallSiteTest = Funcky.DiscriminatedUnion.Migration.Test.MigrationTest<
    Funcky.DiscriminatedUnion.Migration.CallSiteMigrationAnalyzer,
    Funcky.DiscriminatedUnion.Migration.CallSiteMigrationCodeFix>;

namespace Funcky.DiscriminatedUnion.Migration.Test;

public sealed class CallSiteMigrationTest
{
    /// <summary>What the declaration fix (FDU0001) writes for a two-case union.</summary>
    private const string Shape =
        """
        using System;

        namespace Shapes;

        public closed partial record Shape
        {
            public TResult Match<TResult>(Func<Circle, TResult> circle, Func<Rectangle, TResult> rectangle)
                => this switch
                {
                    Circle value => circle(value),
                    Rectangle value => rectangle(value),
                };

            public void Switch(Action<Circle> circle, Action<Rectangle> rectangle)
            {
                switch (this)
                {
                    case Circle value:
                        circle(value);
                        break;
                    case Rectangle value:
                        rectangle(value);
                        break;
                }
            }

            public sealed partial record Circle(double Radius) : Shape;

            public sealed partial record Rectangle(double Width, double Height) : Shape;
        }
        """;

    [Fact]
    public async Task RewritesMatchIntoSwitchExpression()
    {
        const string source =
            """
            using System;

            namespace Shapes;

            public static class Usage
            {
                public static double Area(Shape shape)
                {
                    var area = shape.{|FDU0002:Match|}(
                        circle: c => Math.PI * c.Radius * c.Radius,
                        rectangle: r => r.Width * r.Height);
                    return area;
                }
            }
            """;
        const string fixedSource =
            """
            using System;

            namespace Shapes;

            public static class Usage
            {
                public static double Area(Shape shape)
                {
                    var area = shape switch
                    {
                        Shape.Circle c => Math.PI * c.Radius * c.Radius,
                        Shape.Rectangle r => r.Width * r.Height,
                    };
                    return area;
                }
            }
            """;
        await Verify(source, fixedSource);
    }

    [Fact]
    public async Task MapsPositionalArgumentsMethodGroupsDelegatesAndUnusedParameters()
    {
        const string source =
            """
            using System;

            namespace Shapes;

            public sealed class Usage
            {
                private readonly Func<Shape.Rectangle, string> _describe = r => $"{r.Width}x{r.Height}";

                public string Name(Shape shape) => shape.{|FDU0002:Match|}(_ => "circle", _describe);

                public string Kind(Shape shape) => shape.{|FDU0002:Match|}(rectangle: Describe, circle: c => "round");

                private static string Describe(Shape.Rectangle rectangle) => "rectangle";
            }
            """;
        const string fixedSource =
            """
            using System;

            namespace Shapes;

            public sealed class Usage
            {
                private readonly Func<Shape.Rectangle, string> _describe = r => $"{r.Width}x{r.Height}";

                public string Name(Shape shape) => shape switch
                {
                    Shape.Circle => "circle",
                    Shape.Rectangle rectangle => _describe(rectangle),
                };

                public string Kind(Shape shape) => shape switch
                {
                    Shape.Circle => "round",
                    Shape.Rectangle rectangle => Describe(rectangle),
                };

                private static string Describe(Shape.Rectangle rectangle) => "rectangle";
            }
            """;
        await Verify(source, fixedSource);
    }

    [Fact]
    public async Task RewritesSwitchIntoSwitchStatement()
    {
        const string source =
            """
            using System;
            using System.Collections.Generic;

            namespace Shapes;

            public static class Usage
            {
                public static void Print(Shape shape)
                {
                    shape.{|FDU0002:Switch|}(
                        circle: c => Console.WriteLine(c.Radius),
                        rectangle: r =>
                        {
                            var area = r.Width * r.Height;
                            Console.WriteLine(area);
                            return;
                        });
                }

                public static void Log(Shape shape, List<string> log) => shape.{|FDU0002:Switch|}(circle: _ => log.Add("circle"), rectangle: _ => log.Add("rectangle"));
            }
            """;
        const string fixedSource =
            """
            using System;
            using System.Collections.Generic;

            namespace Shapes;

            public static class Usage
            {
                public static void Print(Shape shape)
                {
                    switch (shape)
                    {
                        case Shape.Circle c:
                            Console.WriteLine(c.Radius);
                            break;
                        case Shape.Rectangle r:
                            {
                                var area = r.Width * r.Height;
                                Console.WriteLine(area);
                            }

                            break;
                    }
                }

                public static void Log(Shape shape, List<string> log)
                {
                    switch (shape)
                    {
                        case Shape.Circle:
                            log.Add("circle");
                            break;
                        case Shape.Rectangle:
                            log.Add("rectangle");
                            break;
                    }
                }
            }
            """;
        await Verify(source, fixedSource);
    }

    [Fact]
    public async Task RenamesPatternVariablesThatClashWithLocals()
    {
        const string source =
            """
            namespace Shapes;

            public static class Usage
            {
                public static double Scaled(Shape shape, double c)
                    => shape.{|FDU0002:Match|}(circle: c => c.Radius, rectangle: r => r.Width) * c;
            }
            """;
        const string fixedSource =
            """
            namespace Shapes;

            public static class Usage
            {
                public static double Scaled(Shape shape, double c)
                    => shape switch
                    {
                        Shape.Circle c1 => c1.Radius,
                        Shape.Rectangle r => r.Width,
                    } * c;
            }
            """;
        await Verify(source, fixedSource);
    }

    [Fact]
    public async Task KeepsTheResultTypeOfAnExplicitTypeArgument()
    {
        const string source =
            """
            namespace Shapes;

            public static class Usage
            {
                public static object Describe(Shape shape)
                {
                    var description = shape.{|FDU0002:Match<object>|}(circle: c => c.Radius, rectangle: r => "rectangle");
                    return description;
                }

                public static double Single(Shape shape) => shape.{|FDU0002:Match|}(circle: c => { return c.Radius; }, rectangle: r => r.Width);
            }
            """;
        const string fixedSource =
            """
            namespace Shapes;

            public static class Usage
            {
                public static object Describe(Shape shape)
                {
                    var description = shape switch
                    {
                        Shape.Circle c => (object)c.Radius,
                        Shape.Rectangle => (object)"rectangle",
                    };
                    return description;
                }

                public static double Single(Shape shape) => shape switch
                {
                    Shape.Circle c => c.Radius,
                    Shape.Rectangle r => r.Width,
                };
            }
            """;
        await Verify(source, fixedSource);
    }

    [Fact]
    public async Task ReportsWithoutFixWhenTheRewriteIsNotEquivalent()
    {
        const string source =
            """
            using System;

            namespace Shapes;

            public sealed class Usage
            {
                public Func<Shape.Circle, double> Radius { get; } = c => c.Radius;

                public double Statements(Shape shape)
                    => shape.{|FDU0002:Match|}(
                        circle: c =>
                        {
                            Console.WriteLine("circle");
                            return c.Radius;
                        },
                        rectangle: r => r.Width);

                public void EarlyReturn(Shape shape)
                    => shape.{|FDU0002:Switch|}(
                        circle: c =>
                        {
                            if (c.Radius > 1)
                            {
                                return;
                            }

                            Console.WriteLine(c);
                        },
                        rectangle: Console.WriteLine);

                public double PropertyArgument(Shape shape) => shape.{|FDU0002:Match|}(circle: Radius, rectangle: r => r.Width);

                public double OnCase(Shape.Circle circle) => circle.{|FDU0002:Match|}(circle: c => c.Radius, rectangle: r => r.Width);
            }
            """;
        var test = new CallSiteTest
        {
            TestState = { Sources = { Shape, source } },
            FixedState = { Sources = { Shape, source } },
        };
        await test.RunAsync();
    }

    [Fact]
    public async Task RewritesCallsWithImplicitThisAndInExpressionBodiedLambdas()
    {
        const string source =
            """
            using System;

            namespace Shapes;

            public partial record Shape
            {
                public double Size() => {|FDU0002:Match|}(circle: c => c.Radius, rectangle: r => r.Width);

                public Action<Shape> Printer() => s => s.{|FDU0002:Switch|}(Console.WriteLine, Console.WriteLine);
            }
            """;
        const string fixedSource =
            """
            using System;

            namespace Shapes;

            public partial record Shape
            {
                public double Size() => this switch
                {
                    Circle c => c.Radius,
                    Rectangle r => r.Width,
                };

                public Action<Shape> Printer() => s =>
                {
                    switch (s)
                    {
                        case Circle circle:
                            Console.WriteLine(circle);
                            break;
                        case Rectangle rectangle:
                            Console.WriteLine(rectangle);
                            break;
                    }
                };
            }
            """;
        await Verify(source, fixedSource);
    }

    [Fact]
    public async Task ParenthesizesOnlyWhereNeededAndLeavesTheArmBodiesAlone()
    {
        const string source =
            """
            namespace Shapes;

            public static class Usage
            {
                public static string Describe(Shape shape)
                    => shape.{|FDU0002:Match|}(circle: c => System.Math.Round(c.Radius), rectangle: r => r.Width).ToString();

                public static void Discard(Shape shape)
                {
                    shape.{|FDU0002:Match|}(circle: c => c.Radius, rectangle: r => r.Width);
                }
            }
            """;
        const string fixedSource =
            """
            namespace Shapes;

            public static class Usage
            {
                public static string Describe(Shape shape)
                    => (shape switch
                    {
                        Shape.Circle c => System.Math.Round(c.Radius),
                        Shape.Rectangle r => r.Width,
                    }).ToString();

                public static void Discard(Shape shape)
                {
                    _ = shape switch
                    {
                        Shape.Circle c => c.Radius,
                        Shape.Rectangle r => r.Width,
                    };
                }
            }
            """;
        await Verify(source, fixedSource);
    }

    [Fact]
    public async Task OrdersFlattenedArmsDerivedFirst()
    {
        const string source =
            """
            using System;

            public closed partial record Node
            {
                public TResult Match<TResult>(Func<Keyword, TResult> keyword, Func<Integer, TResult> integer, Func<Byte, TResult> @byte)
                    => this switch
                    {
                        Keyword value => keyword(value),
                        Byte value => @byte(value),
                        Integer value => integer(value),
                    };

                public sealed partial record Keyword(string Value) : Node;

                public closed partial record Literal : Node;

                public partial record Integer(int Value) : Literal;

                public sealed partial record Byte(int Value) : Integer(Value);
            }

            public static class Usage
            {
                public static string Show(Node node) => node.{|FDU0002:Match|}(keyword: k => k.Value, integer: i => $"{i.Value}", @byte: b => $"0x{b.Value:X2}");
            }
            """;
        const string fixedSource =
            """
            using System;

            public closed partial record Node
            {
                public TResult Match<TResult>(Func<Keyword, TResult> keyword, Func<Integer, TResult> integer, Func<Byte, TResult> @byte)
                    => this switch
                    {
                        Keyword value => keyword(value),
                        Byte value => @byte(value),
                        Integer value => integer(value),
                    };

                public sealed partial record Keyword(string Value) : Node;

                public closed partial record Literal : Node;

                public partial record Integer(int Value) : Literal;

                public sealed partial record Byte(int Value) : Integer(Value);
            }

            public static class Usage
            {
                public static string Show(Node node) => node switch
                {
                    Node.Keyword k => k.Value,
                    Node.Byte b => $"0x{b.Value:X2}",
                    Node.Integer i => $"{i.Value}",
                };
            }
            """;
        await VerifySingle(source, fixedSource);
    }

    [Fact]
    public async Task RewritesNestedCallsOneByOneAndAllAtOnce()
    {
        const string declaration =
            """
            using System;

            public closed partial record SyntaxNode
            {
                public TResult Match<TResult>(Func<Keyword, TResult> keyword, Func<Literal, TResult> literal)
                    => this switch
                    {
                        Keyword value => keyword(value),
                        Literal value => literal(value),
                    };

                public sealed partial record Keyword(string Value) : SyntaxNode;

                public closed partial record Literal : SyntaxNode
                {
                    public TResult Match<TResult>(Func<Integer, TResult> integer, Func<String, TResult> @string)
                        => this switch
                        {
                            Integer value => integer(value),
                            String value => @string(value),
                        };

                    public sealed partial record Integer(int Value) : Literal;

                    public sealed partial record String(string Value) : Literal;
                }
            }

            """;
        const string source =
            declaration
            + """
            public static class Usage
            {
                public static string Show(SyntaxNode node)
                    => node.{|FDU0002:Match|}(
                        keyword: k => k.Value,
                        literal: l => l.{|FDU0002:Match|}(integer: i => i.Value.ToString(), @string: s => s.Value));
            }
            """;
        const string fixedSource =
            declaration
            + """
            public static class Usage
            {
                public static string Show(SyntaxNode node)
                    => node switch
                    {
                        SyntaxNode.Keyword k => k.Value,
                        SyntaxNode.Literal l => l switch
                        {
                            SyntaxNode.Literal.Integer i => i.Value.ToString(),
                            SyntaxNode.Literal.String s => s.Value,
                        },
                    };
            }
            """;
        await VerifySingle(source, fixedSource);
    }

    [Fact]
    public async Task UsesTheConstructedCaseTypesOfAGenericUnion()
    {
        const string source =
            """
            using System;

            public closed partial record Result<T>
            {
                public TResult Match<TResult>(Func<Ok, TResult> ok, Func<Error, TResult> error)
                    => this switch
                    {
                        Ok value => ok(value),
                        Error value => error(value),
                    };

                public sealed partial record Ok(T Value) : Result<T>;

                public sealed partial record Error(string Message) : Result<T>;
            }

            public static class Usage
            {
                public static int Get(Result<int> result) => result.{|FDU0002:Match|}(ok: ok => ok.Value, error: _ => 0);
            }
            """;
        const string fixedSource =
            """
            using System;

            public closed partial record Result<T>
            {
                public TResult Match<TResult>(Func<Ok, TResult> ok, Func<Error, TResult> error)
                    => this switch
                    {
                        Ok value => ok(value),
                        Error value => error(value),
                    };

                public sealed partial record Ok(T Value) : Result<T>;

                public sealed partial record Error(string Message) : Result<T>;
            }

            public static class Usage
            {
                public static int Get(Result<int> result) => result switch
                {
                    Result<int>.Ok ok => ok.Value,
                    Result<int>.Error => 0,
                };
            }
            """;
        await VerifySingle(source, fixedSource);
    }

    [Fact]
    public async Task RewritesTheSwitchCallInTheWrittenOutPartition()
    {
        const string source =
            """
            using System.Collections.Generic;

            namespace Shapes;

            public static partial class ShapeEnumerableExtensions
            {
                public static (IReadOnlyList<Shape.Circle> Circle, IReadOnlyList<Shape.Rectangle> Rectangle) Partition(this IEnumerable<Shape> source)
                {
                    var circleItems = new List<Shape.Circle>();
                    var rectangleItems = new List<Shape.Rectangle>();

                    foreach (var item in source)
                    {
                        item.{|FDU0002:Switch|}(circle: circleItems.Add, rectangle: rectangleItems.Add);
                    }

                    return (circleItems.AsReadOnly(), rectangleItems.AsReadOnly());
                }
            }
            """;
        const string fixedSource =
            """
            using System.Collections.Generic;

            namespace Shapes;

            public static partial class ShapeEnumerableExtensions
            {
                public static (IReadOnlyList<Shape.Circle> Circle, IReadOnlyList<Shape.Rectangle> Rectangle) Partition(this IEnumerable<Shape> source)
                {
                    var circleItems = new List<Shape.Circle>();
                    var rectangleItems = new List<Shape.Rectangle>();

                    foreach (var item in source)
                    {
                        switch (item)
                        {
                            case Shape.Circle circle:
                                circleItems.Add(circle);
                                break;
                            case Shape.Rectangle rectangle:
                                rectangleItems.Add(rectangle);
                                break;
                        }
                    }

                    return (circleItems.AsReadOnly(), rectangleItems.AsReadOnly());
                }
            }
            """;
        await Verify(source, fixedSource);
    }

    [Fact]
    public async Task ReportsWithoutFixInsideExpressionTrees()
    {
        const string source =
            """
            using System;
            using System.Linq.Expressions;

            namespace Shapes;

            public static class Usage
            {
                public static readonly Expression<Func<Shape, double>> Size = s => s.{|FDU0002:Match|}(circle: c => c.Radius, rectangle: r => r.Width);
            }
            """;
        await Verify(source, source);
    }

    [Fact]
    public async Task ConvertsEveryArmToTheResultTypeOnItsOwn()
    {
        const string source =
            """
            using System;

            namespace Shapes;

            public sealed class Box
            {
            }

            public static class Usage
            {
                public static object Boxed(Shape shape) => shape.{|FDU0002:Match<object>|}(_ => 1, _ => 2d);

                public static Box Created(Shape shape)
                {
                    var box = shape.{|FDU0002:Match<Box>|}(_ => new(), _ => new());
                    return box;
                }

                public static object Covariant(Shape shape, Func<Shape.Circle, string> circle, Func<Shape.Rectangle, string> rectangle)
                {
                    var result = shape.{|FDU0002:Match<object>|}(circle, rectangle);
                    return result;
                }
            }
            """;
        const string fixedSource =
            """
            using System;

            namespace Shapes;

            public sealed class Box
            {
            }

            public static class Usage
            {
                public static object Boxed(Shape shape) => shape switch
                {
                    Shape.Circle => (object)1,
                    Shape.Rectangle => (object)2d,
                };

                public static Box Created(Shape shape)
                {
                    var box = shape switch
                    {
                        Shape.Circle => (Box)new(),
                        Shape.Rectangle => (Box)new(),
                    };
                    return box;
                }

                public static object Covariant(Shape shape, Func<Shape.Circle, string> circle, Func<Shape.Rectangle, string> rectangle)
                {
                    var result = shape switch
                    {
                        Shape.Circle circle1 => (object)circle(circle1),
                        Shape.Rectangle rectangle1 => (object)rectangle(rectangle1),
                    };
                    return result;
                }
            }
            """;
        await Verify(source, fixedSource);
    }

    [Fact]
    public async Task DiscardsResultsInEveryVoidContextAndKeepsThrowingHandlersValid()
    {
        const string source =
            """
            using System;

            namespace Shapes;

            public static class Usage
            {
                public static void Touch(Shape shape) => shape.{|FDU0002:Match|}(circle: c => c.Radius, rectangle: r => r.Width);

                public static void Reject(Shape shape)
                {
                    shape.{|FDU0002:Switch|}(
                        circle: _ => throw new InvalidOperationException(),
                        rectangle: r =>
                        {
                            Console.WriteLine(r);
                            throw new ArgumentException(nameof(r));
                        });
                }

                public static double Shadowed(Shape shape)
                {
                    return shape.{|FDU0002:Match|}(circle: c => c.Radius, rectangle: r => r.Width) + c();

                    static double c() => 1;
                }
            }
            """;
        const string fixedSource =
            """
            using System;

            namespace Shapes;

            public static class Usage
            {
                public static void Touch(Shape shape) => _ = shape switch
                {
                    Shape.Circle c => c.Radius,
                    Shape.Rectangle r => r.Width,
                };

                public static void Reject(Shape shape)
                {
                    switch (shape)
                    {
                        case Shape.Circle:
                            throw new InvalidOperationException();
                        case Shape.Rectangle r:
                            Console.WriteLine(r);
                            throw new ArgumentException(nameof(r));
                    }
                }

                public static double Shadowed(Shape shape)
                {
                    return shape switch
                    {
                        Shape.Circle c1 => c1.Radius,
                        Shape.Rectangle r => r.Width,
                    } + c();

                    static double c() => 1;
                }
            }
            """;
        await Verify(source, fixedSource);
    }

    /// <summary>The cases from the review of the first version, where a rewrite would not be equivalent.</summary>
    [Fact]
    public async Task ReportsWithoutFixWhereTheRewriteWouldChangeBehaviour()
    {
        const string source =
            """
            using System;
            using System.IO;
            using System.Linq;

            namespace Shapes;

            public sealed class Holder
            {
                public static Func<Shape.Circle, double> Static = c => c.Radius;

                public Func<Shape.Circle, double> Handler = c => c.Radius;
            }

            public struct Counter
            {
                public int Count;

                public void Add(Shape.Circle circle) => Count++;

                public void Add(Shape.Rectangle rectangle) => Count++;
            }

            public sealed class Handler
            {
                public static implicit operator Func<Shape.Circle, double>(Handler handler) => c => c.Radius;
            }

            public static class Usage
            {
                public static double Directive(Shape shape)
                    => shape.{|FDU0002:Match|}(
            #if DEBUG
                        circle: c => c.Radius,
            #else
                        circle: c => 0,
            #endif
                        rectangle: r => r.Width);

                public static void DiscardNamed(Shape shape)
                {
                    int _ = 0;
                    shape.{|FDU0002:Match|}(circle: c => 1, rectangle: r => 2);
                    Console.WriteLine(_);
                }

                public static double? Conditional(Shape shape) => shape?.{|FDU0002:Match|}(circle: c => c.Radius, rectangle: r => r.Width);

                public static IQueryable<double> Query(IQueryable<Shape> shapes)
                    => from s in shapes select s.{|FDU0002:Match|}(circle: c => c.Radius, rectangle: r => r.Width);

                public static double OtherObject(Shape shape, Holder holder) => shape.{|FDU0002:Match|}(holder.Handler, r => r.Width);

                public static double StaticField(Shape shape) => shape.{|FDU0002:Match|}(Holder.Static, r => r.Width);

                public static void MaybeNull(Shape shape, TextWriter writer) => shape.{|FDU0002:Switch|}(writer.WriteLine, writer.WriteLine);

                public static void Struct(Shape shape, Counter counter) => shape.{|FDU0002:Switch|}(counter.Add, counter.Add);

                public static double Converted(Shape shape, Handler handler) => shape.{|FDU0002:Match|}(handler, r => r.Width);

                public static string Observed(Shape shape, int c) => shape.{|FDU0002:Match|}(circle: c => nameof(c), rectangle: r => "r");

                public static void Declares(Shape shape, double area)
                    => shape.{|FDU0002:Switch|}(circle: c => { var area = c.Radius; Console.WriteLine(area); }, rectangle: Console.WriteLine);
            }
            """;
        var test = new CallSiteTest
        {
            TestState = { Sources = { Shape, source } },
            FixedState = { Sources = { Shape, source } },
        };
        await test.RunAsync();
    }

    [Fact]
    public async Task IgnoresEmptyUnionsAndMatchOverloadsForSomeCases()
    {
        const string source =
            """
            using System;

            namespace Shapes;

            public partial record Shape
            {
                public TResult Match<TResult>(Func<Circle, TResult> circle) => circle((Circle)this);
            }

            public closed partial record Empty
            {
                public TResult Match<TResult>() => throw new InvalidOperationException();

                public void Switch() { }
            }

            public static class Usage
            {
                public static double OnlyCircles(Shape shape) => shape.Match(circle: c => c.Radius);

                public static int Nothing(Empty empty)
                {
                    empty.Switch();
                    return empty.Match<int>();
                }
            }
            """;
        await Verify(source, source);
    }

    [Fact]
    public async Task ReportsWithoutFixForAnonymousCaseTypes()
    {
        const string source =
            """
            using System;

            public closed partial record Result<T>
            {
                public TResult Match<TResult>(Func<Ok, TResult> ok, Func<Error, TResult> error)
                    => this switch
                    {
                        Ok value => ok(value),
                        Error value => error(value),
                    };

                public sealed partial record Ok(T Value) : Result<T>;

                public sealed partial record Error(string Message) : Result<T>;
            }

            public static class Usage
            {
                public static int Get() => Make(new { Answer = 42 }).{|FDU0002:Match|}(ok: ok => ok.Value.Answer, error: _ => 0);

                private static Result<T> Make<T>(T value) => new Result<T>.Ok(value);
            }
            """;
        await VerifySingle(source, source);
    }

    private static async Task VerifySingle(string source, string fixedSource)
        => await new CallSiteTest { TestCode = source, FixedCode = fixedSource }.RunAsync();

    private static async Task Verify(string source, string fixedSource)
    {
        var test = new CallSiteTest
        {
            TestState = { Sources = { Shape, source } },
            FixedState = { Sources = { Shape, fixedSource } },
        };
        await test.RunAsync();
    }
}
