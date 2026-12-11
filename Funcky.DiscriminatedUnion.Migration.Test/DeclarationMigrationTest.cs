using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Testing;
using DeclarationTest = Funcky.DiscriminatedUnion.Migration.Test.MigrationTest<
    Funcky.DiscriminatedUnion.Migration.DeclarationMigrationAnalyzer,
    Funcky.DiscriminatedUnion.Migration.DeclarationMigrationCodeFix>;

namespace Funcky.DiscriminatedUnion.Migration.Test;

public sealed class DeclarationMigrationTest
{
    [Fact]
    public async Task MigratesSimpleUnionAndKeepsCallersCompiling()
    {
        const string source =
            """
            using System;
            using Funcky;

            namespace Shapes;

            /// <summary>A shape.</summary>
            [DiscriminatedUnion]
            public abstract partial record {|FDU0001:Shape|}
            {
                public sealed partial record Circle(double Radius) : Shape;

                public sealed partial record Rectangle(double Width, double Height) : Shape;
            }

            public static class Usage
            {
                public static double Area(Shape shape)
                    => shape.Match(circle: c => Math.PI * c.Radius * c.Radius, rectangle: r => r.Width * r.Height);

                public static void Print(Shape shape)
                    => shape.Switch(circle: Console.WriteLine, rectangle: Console.WriteLine);
            }
            """;
        const string fixedSource =
            """
            using System;
            using Funcky;

            namespace Shapes;

            /// <summary>A shape.</summary>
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

            public static class Usage
            {
                public static double Area(Shape shape)
                    => shape.Match(circle: c => Math.PI * c.Radius * c.Radius, rectangle: r => r.Width * r.Height);

                public static void Print(Shape shape)
                    => shape.Switch(circle: Console.WriteLine, rectangle: Console.WriteLine);
            }
            """;
        await Verify(source, fixedSource);
    }

    [Fact]
    public async Task KeepsNonExhaustiveAsInternalAndHandlesGenericUnions()
    {
        const string source =
            """
            using System;
            using Funcky;

            [DiscriminatedUnion(NonExhaustive = true)]
            public abstract partial record {|FDU0001:Result|}<T>
                where T : notnull
            {
                public sealed partial record Ok(T Value) : Result<T>;

                public sealed partial record Error(Exception Exception) : Result<T>;
            }

            public static class Usage
            {
                public static int Get(Result<int> result) => result.Match(ok: ok => ok.Value, error: _ => 0);
            }
            """;
        const string fixedSource =
            """
            using System;
            using Funcky;

            public closed partial record Result<T>
                where T : notnull
            {
                internal TResult Match<TResult>(Func<Ok, TResult> ok, Func<Error, TResult> error)
                    => this switch
                    {
                        Ok value => ok(value),
                        Error value => error(value),
                    };

                internal void Switch(Action<Ok> ok, Action<Error> error)
                {
                    switch (this)
                    {
                        case Ok value:
                            ok(value);
                            break;
                        case Error value:
                            error(value);
                            break;
                    }
                }

                public sealed partial record Ok(T Value) : Result<T>;

                public sealed partial record Error(Exception Exception) : Result<T>;
            }

            public static class Usage
            {
                public static int Get(Result<int> result) => result.Match(ok: ok => ok.Value, error: _ => 0);
            }
            """;
        await Verify(source, fixedSource);
    }

    [Fact]
    public async Task HonoursMatchResultTypeName()
    {
        const string source =
            """
            [Funcky.DiscriminatedUnion(MatchResultTypeName = "TMatchResult")]
            public abstract partial class {|FDU0001:Union|}<TResult>
            {
                public sealed partial class Variant : Union<TResult>
                {
                }
            }
            """;
        const string fixedSource =
            """
            using System;

            public closed partial class Union<TResult>
            {
                public TMatchResult Match<TMatchResult>(Func<Variant, TMatchResult> variant)
                    => this switch
                    {
                        Variant value => variant(value),
                    };

                public void Switch(Action<Variant> variant)
                {
                    switch (this)
                    {
                        case Variant value:
                            variant(value);
                            break;
                    }
                }

                public sealed partial class Variant : Union<TResult>
                {
                }
            }
            """;
        await Verify(source, fixedSource);
    }

    [Fact]
    public async Task EscapesKeywordsAndAvoidsPatternVariableClashes()
    {
        const string source =
            """
            using System;
            using Funcky;

            [DiscriminatedUnion]
            public abstract partial record {|FDU0001:Token|}
            {
                public sealed partial record True : Token;

                public sealed partial record Value(int Number) : Token;
            }
            """;
        const string fixedSource =
            """
            using System;
            using Funcky;

            public closed partial record Token
            {
                public TResult Match<TResult>(Func<True, TResult> @true, Func<Value, TResult> value)
                    => this switch
                    {
                        True value1 => @true(value1),
                        Value value1 => value(value1),
                    };

                public void Switch(Action<True> @true, Action<Value> value)
                {
                    switch (this)
                    {
                        case True value1:
                            @true(value1);
                            break;
                        case Value value1:
                            value(value1);
                            break;
                    }
                }

                public sealed partial record True : Token;

                public sealed partial record Value(int Number) : Token;
            }
            """;
        await Verify(source, fixedSource);
    }

    [Fact]
    public async Task FlattenClosesAbstractIntermediatesAndOrdersDerivedVariantsFirst()
    {
        const string source =
            """
            using System;
            using Funcky;

            [DiscriminatedUnion(Flatten = true)]
            public abstract partial record {|FDU0001:SyntaxNode|}
            {
                public sealed partial record Keyword(string Value) : SyntaxNode;

                public abstract partial record Literal : SyntaxNode;

                public abstract partial record Number : Literal;

                public partial record Integer(int Value) : Number;

                public sealed partial record Byte(int Value) : Integer(Value);
            }

            public static class Usage
            {
                public static string Show(SyntaxNode node)
                    => node.Match(keyword: k => k.Value, integer: i => i.Value.ToString(), @byte: b => $"0x{b.Value:X2}");
            }
            """;
        const string fixedSource =
            """
            using System;
            using Funcky;

            public closed partial record SyntaxNode
            {
                public TResult Match<TResult>(Func<Keyword, TResult> keyword, Func<Integer, TResult> integer, Func<Byte, TResult> @byte)
                    => this switch
                    {
                        Keyword value => keyword(value),
                        Byte value => @byte(value),
                        Integer value => integer(value),
                    };

                public void Switch(Action<Keyword> keyword, Action<Integer> integer, Action<Byte> @byte)
                {
                    switch (this)
                    {
                        case Keyword value:
                            keyword(value);
                            break;
                        case Byte value:
                            @byte(value);
                            break;
                        case Integer value:
                            integer(value);
                            break;
                    }
                }

                public sealed partial record Keyword(string Value) : SyntaxNode;

                public closed partial record Literal : SyntaxNode;

                public closed partial record Number : Literal;

                public partial record Integer(int Value) : Number;

                public sealed partial record Byte(int Value) : Integer(Value);
            }

            public static class Usage
            {
                public static string Show(SyntaxNode node)
                    => node.Match(keyword: k => k.Value, integer: i => i.Value.ToString(), @byte: b => $"0x{b.Value:X2}");
            }
            """;
        await Verify(source, fixedSource);
    }

    [Fact]
    public async Task MigratesNestedUnionsOneByOneAndAllAtOnce()
    {
        const string source =
            """
            using System;
            using Funcky;

            [DiscriminatedUnion]
            public abstract partial record {|FDU0001:SyntaxNode|}
            {
                public sealed partial record Keyword(string Value) : SyntaxNode;

                [DiscriminatedUnion]
                public abstract partial record {|FDU0001:Literal|} : SyntaxNode
                {
                    public sealed partial record Integer(int Value) : Literal;

                    public sealed partial record String(string Value) : Literal;
                }
            }

            public static class Usage
            {
                public static string Show(SyntaxNode node)
                    => node.Match(
                        keyword: k => k.Value,
                        literal: l => l.Match(integer: i => i.Value.ToString(), @string: s => s.Value));
            }
            """;
        const string fixedSource =
            """
            using System;
            using Funcky;

            public closed partial record SyntaxNode
            {
                public TResult Match<TResult>(Func<Keyword, TResult> keyword, Func<Literal, TResult> literal)
                    => this switch
                    {
                        Keyword value => keyword(value),
                        Literal value => literal(value),
                    };

                public void Switch(Action<Keyword> keyword, Action<Literal> literal)
                {
                    switch (this)
                    {
                        case Keyword value:
                            keyword(value);
                            break;
                        case Literal value:
                            literal(value);
                            break;
                    }
                }

                public sealed partial record Keyword(string Value) : SyntaxNode;

                public closed partial record Literal : SyntaxNode
                {
                    public TResult Match<TResult>(Func<Integer, TResult> integer, Func<String, TResult> @string)
                        => this switch
                        {
                            Integer value => integer(value),
                            String value => @string(value),
                        };

                    public void Switch(Action<Integer> integer, Action<String> @string)
                    {
                        switch (this)
                        {
                            case Integer value:
                                integer(value);
                                break;
                            case String value:
                                @string(value);
                                break;
                        }
                    }

                    public sealed partial record Integer(int Value) : Literal;

                    public sealed partial record String(string Value) : Literal;
                }
            }

            public static class Usage
            {
                public static string Show(SyntaxNode node)
                    => node.Match(
                        keyword: k => k.Value,
                        literal: l => l.Match(integer: i => i.Value.ToString(), @string: s => s.Value));
            }
            """;
        await Verify(source, fixedSource);
    }

    [Fact]
    public async Task WritesTheJsonDerivedTypeAttributesTheGeneratorAdded()
    {
        const string source =
            """
            using System.Text.Json.Serialization;
            using Funcky;

            [DiscriminatedUnion]
            [JsonDerivedType(typeof(Rectangle), typeDiscriminator: 1)]
            public abstract partial record {|FDU0001:Shape|}
            {
                public sealed partial record Rectangle(double Width, double Length) : Shape;

                public sealed partial record Circle(double Radius) : Shape;

                public partial record EquilateralTriangle(double SideLength) : Shape;
            }

            public partial class Outer<TOuter>
            {
                [DiscriminatedUnion]
                [JsonPolymorphic]
                public abstract partial record {|FDU0001:Result|}<T>
                {
                    public sealed partial record Ok(int Value) : Result<T>;

                    public sealed partial record Error(string Message) : Result<T>;
                }
            }
            """;
        const string fixedSource =
            """
            using System;
            using System.Text.Json.Serialization;
            using Funcky;

            [JsonDerivedType(typeof(Rectangle), typeDiscriminator: 1)]
            [JsonDerivedType(typeof(Circle), "Circle")]
            [JsonDerivedType(typeof(EquilateralTriangle), "EquilateralTriangle")]
            public closed partial record Shape
            {
                public TResult Match<TResult>(Func<Rectangle, TResult> rectangle, Func<Circle, TResult> circle, Func<EquilateralTriangle, TResult> equilateralTriangle)
                    => this switch
                    {
                        Rectangle value => rectangle(value),
                        Circle value => circle(value),
                        EquilateralTriangle value => equilateralTriangle(value),
                    };

                public void Switch(Action<Rectangle> rectangle, Action<Circle> circle, Action<EquilateralTriangle> equilateralTriangle)
                {
                    switch (this)
                    {
                        case Rectangle value:
                            rectangle(value);
                            break;
                        case Circle value:
                            circle(value);
                            break;
                        case EquilateralTriangle value:
                            equilateralTriangle(value);
                            break;
                    }
                }

                public sealed partial record Rectangle(double Width, double Length) : Shape;

                public sealed partial record Circle(double Radius) : Shape;

                public partial record EquilateralTriangle(double SideLength) : Shape;
            }

            public partial class Outer<TOuter>
            {
                [JsonPolymorphic]
                [JsonDerivedType(typeof(Outer<>.Result<>.Ok), "Ok")]
                [JsonDerivedType(typeof(Outer<>.Result<>.Error), "Error")]
                public closed partial record Result<T>
                {
                    public TResult Match<TResult>(Func<Ok, TResult> ok, Func<Error, TResult> error)
                        => this switch
                        {
                            Ok value => ok(value),
                            Error value => error(value),
                        };

                    public void Switch(Action<Ok> ok, Action<Error> error)
                    {
                        switch (this)
                        {
                            case Ok value:
                                ok(value);
                                break;
                            case Error value:
                                error(value);
                                break;
                        }
                    }

                    public sealed partial record Ok(int Value) : Result<T>;

                    public sealed partial record Error(string Message) : Result<T>;
                }
            }
            """;
        await Verify(source, fixedSource);
    }

    [Fact]
    public async Task WritesThePartitionExtension()
    {
        const string source =
            """
            using Funcky;

            namespace Results;

            [DiscriminatedUnion(GeneratePartitionExtension = true)]
            public abstract partial record {|FDU0001:Result|}
            {
                public sealed partial record Success : Result;

                public sealed partial record Warning(string Message) : Result;
            }

            public static class Usage
            {
                public static int Count(Result[] items)
                {
                    var (successes, warnings) = items.Partition();
                    return successes.Count + items.Partition(resultSelector: (_, w) => w.Count);
                }
            }
            """;
        const string fixedSource =
            """
            using System;
            using System.Collections.Generic;
            using Funcky;

            namespace Results;

            public closed partial record Result
            {
                public TResult Match<TResult>(Func<Success, TResult> success, Func<Warning, TResult> warning)
                    => this switch
                    {
                        Success value => success(value),
                        Warning value => warning(value),
                    };

                public void Switch(Action<Success> success, Action<Warning> warning)
                {
                    switch (this)
                    {
                        case Success value:
                            success(value);
                            break;
                        case Warning value:
                            warning(value);
                            break;
                    }
                }

                public sealed partial record Success : Result;

                public sealed partial record Warning(string Message) : Result;
            }

            public static partial class ResultEnumerableExtensions
            {
                public static (IReadOnlyList<Result.Success> Success, IReadOnlyList<Result.Warning> Warning) Partition(this IEnumerable<Result> source)
                {
                    var successItems = new List<Result.Success>();
                    var warningItems = new List<Result.Warning>();

                    foreach (var item in source)
                    {
                        item.Switch(success: successItems.Add, warning: warningItems.Add);
                    }

                    return (successItems.AsReadOnly(), warningItems.AsReadOnly());
                }

                public static TResult Partition<TResult>(this IEnumerable<Result> source, Func<IReadOnlyList<Result.Success>, IReadOnlyList<Result.Warning>, TResult> resultSelector)
                {
                    var successItems = new List<Result.Success>();
                    var warningItems = new List<Result.Warning>();

                    foreach (var item in source)
                    {
                        item.Switch(success: successItems.Add, warning: warningItems.Add);
                    }

                    return resultSelector(successItems.AsReadOnly(), warningItems.AsReadOnly());
                }
            }

            public static class Usage
            {
                public static int Count(Result[] items)
                {
                    var (successes, warnings) = items.Partition();
                    return successes.Count + items.Partition(resultSelector: (_, w) => w.Count);
                }
            }
            """;
        await Verify(source, fixedSource);
    }

    [Fact]
    public async Task MigratesEmptyUnion()
    {
        const string source =
            """
            [Funcky.DiscriminatedUnion]
            public abstract partial record {|FDU0001:Empty|}
            {
            }
            """;
        const string fixedSource =
            """
            using System;

            public closed partial record Empty
            {
                public TResult Match<TResult>() => throw new InvalidOperationException();

                public void Switch() { }
            }
            """;
        await Verify(source, fixedSource);
    }

    [Fact]
    public async Task ReplacesAbstractOnEveryPartOfAPartialUnion()
    {
        var test = new DeclarationTest
        {
            TestState =
            {
                Sources =
                {
                    """
                    using Funcky;

                    [DiscriminatedUnion]
                    public partial record {|FDU0001:Shape|}
                    {
                        public sealed partial record Circle(double Radius) : Shape;
                    }
                    """,
                    """
                    public abstract partial record Shape
                    {
                        public double Scale { get; init; } = 1;
                    }
                    """,
                },
            },
            FixedState =
            {
                Sources =
                {
                    """
                    using System;
                    using Funcky;

                    public closed partial record Shape
                    {
                        public TResult Match<TResult>(Func<Circle, TResult> circle)
                            => this switch
                            {
                                Circle value => circle(value),
                            };

                        public void Switch(Action<Circle> circle)
                        {
                            switch (this)
                            {
                                case Circle value:
                                    circle(value);
                                    break;
                            }
                        }

                        public sealed partial record Circle(double Radius) : Shape;
                    }
                    """,
                    """
                    public partial record Shape
                    {
                        public double Scale { get; init; } = 1;
                    }
                    """,
                },
            },
        };
        await test.RunAsync();
    }

    [Fact]
    public async Task IsSilentBeforeCSharp15()
    {
        const string source =
            """
            [Funcky.DiscriminatedUnion]
            public abstract partial record Shape
            {
                public sealed partial record Circle(double Radius) : Shape;
            }
            """;
        await new DeclarationTest(LanguageVersion.CSharp14) { TestCode = source, FixedCode = source }.RunAsync();
    }

    [Fact]
    public async Task ReportsWithoutFixWhenTheTargetFrameworkLacksIsClosedTypeAttribute()
    {
        const string source =
            """
            [Funcky.DiscriminatedUnion]
            public abstract partial class {|FDU0001:Shape|}
            {
                public sealed partial class Circle : Shape
                {
                }
            }
            """;
        var test = new DeclarationTest
        {
            ReferenceAssemblies = TestReferenceAssemblies.NetStandard20,
            TestCode = source,
            FixedCode = source.Replace("{|FDU0001:Shape|}", "Shape", StringComparison.Ordinal),
        };
        test.FixedState.ExpectedDiagnostics.Add(new DiagnosticResult(Diagnostics.MigrateDeclaration).WithSpan(2, 31, 2, 36).WithArguments("Shape"));
        await test.RunAsync();
    }

    [Fact]
    public async Task OffersTheFixOnOlderTargetFrameworksWithAPolyfill()
    {
        const string polyfill =
            """
            namespace System.Runtime.CompilerServices
            {
                [AttributeUsage(AttributeTargets.Class, Inherited = false)]
                internal sealed class IsClosedTypeAttribute : Attribute
                {
                }

                [AttributeUsage(AttributeTargets.All, AllowMultiple = true, Inherited = false)]
                internal sealed class CompilerFeatureRequiredAttribute : Attribute
                {
                    public CompilerFeatureRequiredAttribute(string featureName) => FeatureName = featureName;

                    public string FeatureName { get; }

                    public bool IsOptional { get; set; }
                }
            }
            """;
        var test = new DeclarationTest
        {
            ReferenceAssemblies = TestReferenceAssemblies.NetStandard20,
            TestState =
            {
                Sources =
                {
                    """
                    [Funcky.DiscriminatedUnion]
                    public abstract partial class {|FDU0001:Shape|}
                    {
                        public sealed partial class Circle : Shape
                        {
                        }
                    }
                    """,
                    polyfill,
                },
            },
            FixedState =
            {
                Sources =
                {
                    """
                    using System;

                    public closed partial class Shape
                    {
                        public TResult Match<TResult>(Func<Circle, TResult> circle)
                            => this switch
                            {
                                Circle value => circle(value),
                            };

                        public void Switch(Action<Circle> circle)
                        {
                            switch (this)
                            {
                                case Circle value:
                                    circle(value);
                                    break;
                            }
                        }

                        public sealed partial class Circle : Shape
                        {
                        }
                    }
                    """,
                    polyfill,
                },
            },
        };
        await test.RunAsync();
    }

    [Fact]
    public async Task AvoidsTypeParameterNamesForThePatternVariable()
    {
        const string source =
            """
            [Funcky.DiscriminatedUnion(MatchResultTypeName = "value")]
            public abstract partial record {|FDU0001:Union|}
            {
                public sealed partial record Variant : Union;
            }
            """;
        const string fixedSource =
            """
            using System;

            public closed partial record Union
            {
                public value Match<value>(Func<Variant, value> variant)
                    => this switch
                    {
                        Variant value1 => variant(value1),
                    };

                public void Switch(Action<Variant> variant)
                {
                    switch (this)
                    {
                        case Variant value1:
                            variant(value1);
                            break;
                    }
                }

                public sealed partial record Variant : Union;
            }
            """;
        await Verify(source, fixedSource);
    }

    [Fact]
    public async Task KeepsMatchVirtualWhenHandWrittenCodeOverridesIt()
    {
        const string source =
            """
            using System;
            using Funcky;

            [DiscriminatedUnion]
            public abstract partial record {|FDU0001:Shape|}
            {
                public partial record Circle(double Radius) : Shape;

                public sealed partial record Square(double Side) : Shape;
            }

            public sealed record Ring(double Radius) : Shape.Circle(Radius)
            {
                public override TResult Match<TResult>(Func<Shape.Circle, TResult> circle, Func<Shape.Square, TResult> square)
                    => circle(this);
            }
            """;
        const string fixedSource =
            """
            using System;
            using Funcky;

            public closed partial record Shape
            {
                public virtual TResult Match<TResult>(Func<Circle, TResult> circle, Func<Square, TResult> square)
                    => this switch
                    {
                        Circle value => circle(value),
                        Square value => square(value),
                    };

                public void Switch(Action<Circle> circle, Action<Square> square)
                {
                    switch (this)
                    {
                        case Circle value:
                            circle(value);
                            break;
                        case Square value:
                            square(value);
                            break;
                    }
                }

                public partial record Circle(double Radius) : Shape;

                public sealed partial record Square(double Side) : Shape;
            }

            public sealed record Ring(double Radius) : Shape.Circle(Radius)
            {
                public override TResult Match<TResult>(Func<Shape.Circle, TResult> circle, Func<Shape.Square, TResult> square)
                    => circle(this);
            }
            """;
        await Verify(source, fixedSource);
    }

    /// <summary>
    /// Closing <c>Reserved</c> does not help: a switch over the closed base still reports it as uncovered (CS8509),
    /// although it has no instances. Without a Match parameter for it there is no equivalent arm.
    /// </summary>
    [Fact]
    public async Task ReportsWithoutFixForFlattenedAbstractBranchesWithoutConcreteCases()
    {
        const string source =
            """
            [Funcky.DiscriminatedUnion(Flatten = true)]
            public abstract partial record {|FDU0001:Node|}
            {
                public sealed partial record Leaf : Node;

                public abstract partial record Reserved : Node;
            }
            """;
        var test = new DeclarationTest { TestCode = source };
        test.FixedState.Sources.Add(source);
        await test.RunAsync();
    }

    [Fact]
    public async Task KeepsCommentsAroundTheRemovedAttributeAndAbstractModifier()
    {
        var test = new DeclarationTest
        {
            TestState =
            {
                Sources =
                {
                    """
                    namespace Shapes
                    {
                        /// <summary>A shape.</summary>
                        [Funcky.DiscriminatedUnion] // generated Match
                        // keep this note
                        public partial record {|FDU0001:Shape|}
                        {
                            public sealed partial record Circle : Shape;
                        }

                        [System.Serializable] [Funcky.DiscriminatedUnion] public partial record {|FDU0001:Other|}
                        {
                            public sealed partial record Case : Other;
                        }
                    }
                    """,
                    """
                    namespace Shapes
                    {
                        /// <summary>The other part.</summary>
                        abstract partial record Shape;

                        abstract partial record Other;
                    }
                    """,
                },
            },
            FixedState =
            {
                Sources =
                {
                    """
                    using System;

                    namespace Shapes
                    {
                        /// <summary>A shape.</summary>
                        // generated Match
                        // keep this note
                        public closed partial record Shape
                        {
                            public TResult Match<TResult>(Func<Circle, TResult> circle)
                                => this switch
                                {
                                    Circle value => circle(value),
                                };

                            public void Switch(Action<Circle> circle)
                            {
                                switch (this)
                                {
                                    case Circle value:
                                        circle(value);
                                        break;
                                }
                            }

                            public sealed partial record Circle : Shape;
                        }

                        [System.Serializable] public closed partial record Other
                        {
                            public TResult Match<TResult>(Func<Case, TResult> @case)
                                => this switch
                                {
                                    Case value => @case(value),
                                };

                            public void Switch(Action<Case> @case)
                            {
                                switch (this)
                                {
                                    case Case value:
                                        @case(value);
                                        break;
                                }
                            }

                            public sealed partial record Case : Other;
                        }
                    }
                    """,
                    """
                    namespace Shapes
                    {
                        /// <summary>The other part.</summary>
                        partial record Shape;

                        partial record Other;
                    }
                    """,
                },
            },
        };
        await test.RunAsync();
    }

    [Fact]
    public async Task ReportsWithoutFixWhenTheDeclarationDependsOnConditionalCompilation()
    {
        const string source =
            """
            #define FEATURE

            #if FEATURE
            [Funcky.DiscriminatedUnion]
            #endif
            public abstract partial record {|FDU0001:Guarded|}
            {
                public sealed partial record Case : Guarded;
            }

            [Funcky.DiscriminatedUnion]
            public abstract partial record {|FDU0001:Shape|}
            {
                public sealed partial record Circle : Shape;
            #if FEATURE
                public sealed partial record Square : Shape;
            #endif
            }
            """;
        var test = new DeclarationTest { TestCode = source };
        test.FixedState.Sources.Add(source);
        await test.RunAsync();
    }

    private static async Task Verify(string source, string fixedSource, params DiagnosticResult[] remainingDiagnostics)
    {
        var test = new DeclarationTest
        {
            TestCode = source,
            FixedCode = fixedSource,
        };
        test.FixedState.ExpectedDiagnostics.AddRange(remainingDiagnostics);
        await test.RunAsync();
    }
}
