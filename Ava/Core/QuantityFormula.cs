using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace BIMassist.Ava.Core;

/// <summary>Pure decimal arithmetic; typed takeoff also checks dimensions and normalizes physical inputs.</summary>
public static class QuantityFormula
{
    /// <summary>Returns unique, ordinal parameter names in first-use order after checking syntax.</summary>
    public static IReadOnlyList<string> GetParameterNames(string expression)
    {
        var parser = new Parser(expression);
        parser.Parse();
        return parser.Names.AsReadOnly();
    }

    /// <summary>Checks syntax and exact bindings without performing arithmetic.</summary>
    public static void Validate(string expression, IEnumerable<string> boundNames)
    {
        if (boundNames == null) throw new InvalidDataException("Binding names are required.");
        var required = new HashSet<string>(GetParameterNames(expression), StringComparer.Ordinal);
        var bound = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in boundNames)
        {
            if (!IsValidName(name)) throw new InvalidDataException("Invalid binding name.");
            if (!bound.Add(name)) throw new InvalidDataException($"Duplicate binding '{name}'.");
            if (!required.Contains(name)) throw new InvalidDataException($"Unused binding '{name}'.");
        }
        foreach (var name in required)
            if (!bound.Contains(name)) throw new InvalidDataException($"Missing binding '{name}'. Add it with 'Parameter hinzufügen…' and bind it to the intended Revit source; the formula name must match exactly.");
    }

    /// <summary>Evaluates decimal arithmetic; negative results are not clamped. Extra values are ignored.</summary>
    public static decimal Evaluate(string expression, IReadOnlyDictionary<string, decimal> values)
        => EvaluateExpression(expression, values, false);

    internal static decimal EvaluateReb91Numeric(string expression)
        => EvaluateExpression(expression, new Dictionary<string, decimal>(), true);

    private static decimal EvaluateExpression(string expression, IReadOnlyDictionary<string, decimal> values, bool reb)
    {
        if (values == null) throw new InvalidDataException("Parameter values are required.");
        var instructions = new Parser(expression, reb).Parse();
        // Do not inherit a caller's case-insensitive comparer.
        var exactValues = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var pair in values) exactValues.Add(pair.Key, pair.Value);
        var stack = new Stack<decimal>();
        try
        {
            foreach (var instruction in instructions)
            {
                if (instruction.Operator == '#')
                {
                    if (instruction.Units != null) throw new InvalidDataException("Einheitenliterale erfordern eine dimensionsgeprüfte Formel mit Ergebniseinheit.");
                    stack.Push(instruction.Number);
                    continue;
                }
                if (instruction.Operator == '$')
                {
                    if (!exactValues.TryGetValue(instruction.Name!, out var value))
                        throw new InvalidDataException($"Missing value for parameter '{instruction.Name}'.");
                    stack.Push(value);
                    continue;
                }
                var right = stack.Pop();
                if (instruction.Operator == 'P') { stack.Push(right); continue; }
                if (instruction.Operator == 'N') { stack.Push(-right); continue; }
                if (instruction.Operator == 'R') { stack.Push(SquareRoot(right)); continue; }
                var left = stack.Pop();
                if (reb && instruction.Operator == '^' && right == 1)
                    throw new InvalidDataException("REB91 erlaubt keine Potenz mit Exponent 1; Formel vor Export äquivalent umformen.");
                stack.Push(instruction.Operator switch
                {
                    '+' => left + right,
                    '-' => left - right,
                    '*' => left * right,
                    '/' => left / right,
                    '^' => Power(left, right),
                    _ => throw new InvalidDataException("Unsupported operator.")
                });
            }
            return stack.Pop();
        }
        catch (DivideByZeroException ex)
        {
            throw new InvalidDataException("Formula division by zero.", ex);
        }
        catch (OverflowException ex)
        {
            throw new InvalidDataException("Formula decimal overflow.", ex);
        }
    }

    private readonly record struct Dimension(decimal Length = 0, decimal Angle = 0, decimal Mass = 0, decimal Count = 0, decimal Lump = 0)
    {
        public static Dimension operator +(Dimension a, Dimension b) =>
            new(a.Length + b.Length, a.Angle + b.Angle, a.Mass + b.Mass,
                a.Count + b.Count, a.Lump + b.Lump);
        public static Dimension operator -(Dimension a, Dimension b) =>
            new(a.Length - b.Length, a.Angle - b.Angle, a.Mass - b.Mass,
                a.Count - b.Count, a.Lump - b.Lump);
        public static Dimension operator *(Dimension a, decimal exponent) =>
            new(a.Length * exponent, a.Angle * exponent, a.Mass * exponent,
                a.Count * exponent, a.Lump * exponent);
    }

    private readonly record struct DimensionalValue(decimal Number, Dimension Dimension, bool LiteralOnly = false, string Expression = "");

    private static Dimension UnitDimension(string? baseUnit) => baseUnit switch
    {
        "m" => new(Length: 1), "m2" => new(Length: 2), "m3" => new(Length: 3),
        "rad" => new(Angle: 1), "kg" => new(Mass: 1), "kg/m3" => new(Length: -3, Mass: 1),
        "St" => new(Count: 1), "psch" => new(Lump: 1),
        _ => new()
    };

    /// <summary>Inputs are normalized to physical base units before arithmetic. A numeric
    /// literal added to a physical value is interpreted in the declared result unit.</summary>
    public static decimal EvaluateWithUnits(string expression,
        IReadOnlyDictionary<string, (decimal Value, string Unit, string Spec)> inputs, string resultUnit,
        IReadOnlySet<string>? allowDeclaredQuantityUnits = null)
        => EvaluateTyped(expression, inputs, resultUnit, allowDeclaredQuantityUnits: allowDeclaredQuantityUnits).Number;

    /// <summary>Substitutes the same typed arithmetic used by takeoff. REB 23.003 (2009)
    /// section 2.1.4 uses ** for powers/roots, no sqrt function, and no exponent one.</summary>
    public static string CreateReb91Approach(string expression,
        IReadOnlyDictionary<string, (decimal Value, string Unit, string Spec)> inputs, string resultUnit, string lvUnit,
        IReadOnlySet<string>? allowDeclaredQuantityUnits = null)
    {
        var output = EvaluateTyped(expression, inputs, resultUnit, true, allowDeclaredQuantityUnits);
        return ConvertExpression(output.Expression, resultUnit, lvUnit);
    }

    private static string RebNumber(decimal value) => value < 0
        ? "(" + value.ToString("0.############################", CultureInfo.InvariantCulture).Replace('.', ',') + ")"
        : value.ToString("0.############################", CultureInfo.InvariantCulture).Replace('.', ',');

    private static string ConvertExpression(string expression, string source, string target) => source == target
        ? expression : "(" + expression + "*" + RebNumber(UnitCatalog.Convert(1, source, target)) + ")";

    private static string RebOperation(char op, string left, string right, decimal exponent = 0) => op switch
    {
        'P' => right,
        'N' => "(-" + right + ")",
        'R' => "(" + right + "**(0,5))",
        '^' => exponent == 1 ? left : "(" + left + "**(" + right + "))",
        _ => "(" + left + op + right + ")"
    };

    private static DimensionalValue NormalizeLiteral(Instruction instruction)
    {
        var number = instruction.Number;
        var expression = RebNumber(number);
        if (instruction.Units == null) return new(number, new(), true, expression);
        var dimension = new Dimension();
        foreach (var term in instruction.Units)
        {
            dimension = term.Divide ? dimension - term.Dimension : dimension + term.Dimension;
            if (term.Scale == 1m) continue;
            number = term.Divide ? number / term.Scale : number * term.Scale;
            expression = RebOperation(term.Divide ? '/' : '*', expression, RebNumber(term.Scale));
        }
        return new(number, dimension, false, expression);
    }

    private static DimensionalValue EvaluateTyped(string expression,
        IReadOnlyDictionary<string, (decimal Value, string Unit, string Spec)> inputs, string resultUnit,
        bool exactLiterals = false, IReadOnlySet<string>? allowDeclaredQuantityUnits = null)
    {
        if (inputs == null) throw new InvalidDataException("Formula inputs are required.");
        var instructions = new Parser(expression, exactLiterals).Parse();
        bool declaredConstant = inputs.Count == 0 && instructions.All(i => i.Operator != '$' && i.Units == null);
        var resultBase = UnitCatalog.BaseUnit(resultUnit);
        if (!declaredConstant && resultBase == null)
            throw new InvalidDataException($"Unbekannte Formelergebniseinheit '{resultUnit}'.");
        var expectedDimension = UnitDimension(resultBase);
        var stack = new Stack<DimensionalValue>();
        try
        {
            foreach (var instruction in instructions)
            {
                if (instruction.Operator == '#') { stack.Push(NormalizeLiteral(instruction)); continue; }
                if (instruction.Operator == '$')
                {
                    if (!inputs.TryGetValue(instruction.Name!, out var input))
                        throw new InvalidDataException($"Missing value for parameter '{instruction.Name}'.");
                    bool validInput = allowDeclaredQuantityUnits?.Contains(instruction.Name!) == true
                        ? UnitCatalog.Allows(input.Spec, input.Unit) : UnitCatalog.AllowsFormulaInput(input.Spec, input.Unit);
                    if (!validInput)
                        throw new InvalidDataException($"Unbekannte Eingabeeinheit '{input.Unit}' für Formelparameter '{instruction.Name}'.");
                    var inputBase = UnitCatalog.BaseUnit(input.Unit)!;
                    var normalized = UnitCatalog.Convert(input.Value, input.Unit, inputBase);
                    stack.Push(new(normalized, UnitDimension(inputBase), false,
                        ConvertExpression(RebNumber(input.Value), input.Unit, inputBase)));
                    continue;
                }
                var right = stack.Pop();
                if (instruction.Operator is 'P' or 'N')
                {
                    stack.Push(right with { Number = instruction.Operator == 'N' ? -right.Number : right.Number,
                        Expression = RebOperation(instruction.Operator, "", right.Expression) });
                    continue;
                }
                if (instruction.Operator == 'R')
                {
                    stack.Push(new(SquareRoot(right.Number), right.Dimension * 0.5m, right.LiteralOnly,
                        RebOperation('R', "", right.Expression)));
                    continue;
                }
                var left = stack.Pop();
                if (instruction.Operator is '+' or '-')
                {
                    if (left.Dimension != right.Dimension)
                    {
                        if (left.LiteralOnly && right.Dimension == expectedDimension && resultBase is not (null or "St" or "psch"))
                            left = left with { Number = UnitCatalog.Convert(left.Number, resultUnit, resultBase), Dimension = right.Dimension,
                                Expression = ConvertExpression(left.Expression, resultUnit, resultBase) };
                        else if (right.LiteralOnly && left.Dimension == expectedDimension && resultBase is not (null or "St" or "psch"))
                            right = right with { Number = UnitCatalog.Convert(right.Number, resultUnit, resultBase), Dimension = left.Dimension,
                                Expression = ConvertExpression(right.Expression, resultUnit, resultBase) };
                        else throw new InvalidDataException("Formel-Dimensionen der Addition/Subtraktion stimmen nicht überein.");
                    }
                    stack.Push(new(instruction.Operator == '+' ? left.Number + right.Number : left.Number - right.Number,
                        left.Dimension, left.LiteralOnly && right.LiteralOnly, RebOperation(instruction.Operator, left.Expression, right.Expression)));
                }
                else if (instruction.Operator is '*' or '/')
                {
                    stack.Push(new(instruction.Operator == '*' ? left.Number * right.Number : left.Number / right.Number,
                        instruction.Operator == '*' ? left.Dimension + right.Dimension : left.Dimension - right.Dimension,
                        left.LiteralOnly && right.LiteralOnly, RebOperation(instruction.Operator, left.Expression, right.Expression)));
                }
                else if (instruction.Operator == '^')
                {
                    if (right.Dimension != new Dimension())
                        throw new InvalidDataException("Formel-Exponent muss dimensionslos sein.");
                    stack.Push(new(Power(left.Number, right.Number), left.Dimension * right.Number,
                        left.LiteralOnly && right.LiteralOnly, RebOperation('^', left.Expression, right.Expression, right.Number)));
                }
                else throw new InvalidDataException("Unsupported formula operator.");
            }
            var output = stack.Pop();
            if (declaredConstant) return output;
            if (output.Dimension != expectedDimension)
                throw new InvalidDataException($"Formel-Dimension passt nicht zur Ergebniseinheit '{resultUnit}'. NUMBER/INTEGER hat keine verifizierbare physikalische Einheit.");
            return resultBase == null ? output : output with { Number = UnitCatalog.Convert(output.Number, resultBase, resultUnit),
                Expression = ConvertExpression(output.Expression, resultBase, resultUnit) };
        }
        catch (DivideByZeroException ex) { throw new InvalidDataException("Formula division by zero.", ex); }
        catch (OverflowException ex) { throw new InvalidDataException("Formula decimal overflow.", ex); }
    }

    private static decimal SquareRoot(decimal value)
    {
        if (value < 0) throw new InvalidDataException("Formula square root requires a nonnegative value.");
        if (value == 0) return 0;
        decimal guess = (decimal)Math.Sqrt((double)value);
        // Decimal Newton steps retain exact squares and avoid binary floating-point output.
        for (int i = 0; i < 64; i++)
        {
            var next = (guess + value / guess) / 2;
            if (next == guess) return next;
            guess = next;
        }
        return guess;
    }

    private static decimal Power(decimal basis, decimal exponent)
    {
        if (basis == 0 && exponent <= 0) throw new InvalidDataException("Zero cannot have a nonpositive exponent.");
        if (exponent == 0) return 1;
        if (exponent == 0.5m) return SquareRoot(basis);
        if (exponent == decimal.Truncate(exponent) && exponent >= -96 && exponent <= 96)
        {
            bool reciprocal = exponent < 0;
            int n = (int)Math.Abs(exponent);
            decimal result = 1, factor = basis;
            while (n > 0)
            {
                if ((n & 1) != 0) result *= factor;
                n >>= 1;
                if (n > 0) factor *= factor;
            }
            return reciprocal ? 1 / result : result;
        }
        if (basis < 0) throw new InvalidDataException("Fractional powers of negative values are not supported.");
        var approximate = Math.Pow((double)basis, (double)exponent);
        if (!double.IsFinite(approximate) || approximate > (double)decimal.MaxValue || approximate < (double)decimal.MinValue)
            throw new InvalidDataException("Formula power exceeds the decimal range.");
        return (decimal)approximate;
    }

    private static bool IsValidName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name == name.Trim() && name.IndexOfAny(new[] { '[', ']' }) < 0;

    private readonly record struct UnitTerm(Dimension Dimension, decimal Scale, bool Divide);
    private readonly record struct Instruction(char Operator, decimal Number = 0, string? Name = null, UnitTerm[]? Units = null);

    private sealed class Parser
    {
        private readonly string text;
        private readonly bool exactLiterals;
        private readonly List<Instruction> instructions = new();
        private readonly HashSet<string> nameSet = new(StringComparer.Ordinal);
        internal List<string> Names { get; } = new();
        private int position;
        private int depth;

        internal Parser(string text, bool exactLiterals = false)
        {
            if (text == null || text.Length > 2048)
                throw new InvalidDataException("Formula must be non-null and at most 2048 characters.");
            this.text = text;
            this.exactLiterals = exactLiterals;
        }

        internal List<Instruction> Parse()
        {
            Expression();
            SkipWhitespace();
            if (position != text.Length)
            {
                var message = position < text.Length && char.IsLetter(text[position])
                    ? "Unexpected text. Declare each parameter name with 'Parameter hinzufügen…'; simple names may be bare and names containing spaces must use [Name] (use 'Name in Formel einfügen')."
                    : "Unexpected token.";
                throw Error(message);
            }
            return instructions;
        }

        private void Expression()
        {
            Term();
            while (Take('+', '-') is var op && op != '\0')
            {
                Term();
                Emit(new Instruction(op));
            }
        }

        private void Term()
        {
            Unary();
            while (Take('*', '/') is var op && op != '\0')
            {
                Unary();
                Emit(new Instruction(op));
            }
        }

        private void Unary()
        {
            var op = Take('+', '-');
            if (op != '\0')
            {
                EnterNesting();
                Unary();
                depth--;
                Emit(new Instruction(op == '+' ? 'P' : 'N'));
            }
            else PowerExpression();
        }
        private void PowerExpression()
        {
            Primary();
            if (Take('^') != '\0')
            {
                EnterNesting();
                Unary(); // Right-associative and permits signed exponents.
                depth--;
                Emit(new Instruction('^'));
            }
        }

        private void Primary()
        {
            if (Take('(') != '\0')
            {
                EnterNesting();
                Expression();
                depth--;
                if (Take(')') == '\0') throw Error("Missing closing parenthesis.");
                return;
            }
            SkipWhitespace();
            if (position < text.Length && text[position] == '[')
            {
                position++;
                var nameStart = position;
                while (position < text.Length && text[position] != ']') position++;
                if (position == text.Length) throw Error("Missing closing parameter bracket.");
                var name = text.Substring(nameStart, position - nameStart);
                position++;
                if (!IsValidName(name)) throw Error("Invalid bracketed parameter name.");
                Parameter(name);
                return;
            }
            var identifierStart = position;
            if (TakeIdentifierCharacter(first: true))
            {
                while (TakeIdentifierCharacter(first: false)) { }
                var name = text.Substring(identifierStart, position - identifierStart);
                if (name == "sqrt" && Take('(') != '\0')
                {
                    EnterNesting();
                    Expression();
                    depth--;
                    if (Take(')') == '\0') throw Error("Missing closing square-root parenthesis.");
                    Emit(new Instruction('R'));
                }
                else Parameter(name);
                return;
            }
            var start = position;
            while (position < text.Length && text[position] >= '0' && text[position] <= '9') position++;
            if (position < text.Length && (text[position] == '.' || text[position] == ','))
            {
                position++;
                while (position < text.Length && text[position] >= '0' && text[position] <= '9') position++;
            }
            var literal = text.Substring(start, position - start).Replace(',', '.');
            var separator = literal.IndexOf('.');
            var whole = (separator < 0 ? literal : literal.Substring(0, separator)).TrimStart('0');
            const string maximum = "79228162514264337593543950335";
            // Decimal.TryParse can round MaxValue + a small fraction back to MaxValue.
            // Check the literal's magnitude before allowing decimal precision rounding.
            if (whole.Length > maximum.Length || (whole.Length == maximum.Length &&
                (string.CompareOrdinal(whole, maximum) > 0 || (whole == maximum && separator >= 0 &&
                    literal.Substring(separator + 1).Trim('0').Length > 0))))
                throw Error("Decimal literal overflow.");
            if (position == start || !decimal.TryParse(literal,
                    NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
                throw Error("Expected decimal literal.");
            if (exactLiterals)
            {
                var fraction = separator < 0 ? "" : literal[(separator + 1)..].TrimEnd('0');
                var exact = (whole.Length == 0 ? "0" : whole) + (fraction.Length == 0 ? "" : "." + fraction);
                if (exact != number.ToString("0.############################", CultureInfo.InvariantCulture))
                    throw Error("REB91 literal precision exceeds the exact decimal range; refusing rounding or a fallback constant.");
            }
            Emit(new Instruction('#', number, Units: ParseLiteralUnits()));
        }

        private UnitTerm[]? ParseLiteralUnits()
        {
            // A bracket immediately after a decimal is a unit expression; [Name] alone is a parameter.
            if (position == text.Length || text[position] != '[') return null;
            position++;
            var terms = new List<UnitTerm>();
            var op = '*';
            while (true)
            {
                var start = position;
                while (position < text.Length && text[position] is not ('*' or '/' or ']')) position++;
                if (position == text.Length) throw Error("Schließende Klammer für Einheitenliteral fehlt.");
                var unit = text[start..position].Trim();
                var baseUnit = UnitCatalog.BaseUnit(unit) ?? throw Error($"Unbekannte Einheit '{unit}' im Einheitenliteral.");
                terms.Add(new(UnitDimension(baseUnit), UnitCatalog.Convert(1m, unit, baseUnit), op == '/'));
                op = text[position++];
                if (op == ']') return terms.ToArray();
            }
        }

        private bool TakeIdentifierCharacter(bool first)
        {
            if (position >= text.Length || !Rune.TryGetRuneAt(text, position, out var rune)) return false;
            if (rune.Value != '_' && !(first ? Rune.IsLetter(rune) : Rune.IsLetterOrDigit(rune))) return false;
            position += rune.Utf16SequenceLength;
            return true;
        }

        private void EnterNesting()
        {
            if (++depth > 32) throw Error("Formula nesting/unary depth exceeds 32.");
        }

        private void Emit(Instruction instruction)
        {
            // Postfix instructions correspond one-to-one to arithmetic tree nodes.
            if (instructions.Count == 256) throw Error("Formula exceeds 256 nodes.");
            instructions.Add(instruction);
        }

        private void Parameter(string name)
        {
            if (nameSet.Add(name)) Names.Add(name);
            Emit(new Instruction('$', Name: name));
        }

        private char Take(char first, char second = '\0')
        {
            SkipWhitespace();
            if (position < text.Length && (text[position] == first || (second != '\0' && text[position] == second)))
                return text[position++];
            return '\0';
        }

        private void SkipWhitespace()
        {
            while (position < text.Length && char.IsWhiteSpace(text[position])) position++;
        }

        private InvalidDataException Error(string message) => new InvalidDataException($"{message} At position {position}.");
    }
}
