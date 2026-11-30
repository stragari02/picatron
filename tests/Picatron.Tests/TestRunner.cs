using System.Reflection;

namespace Picatron.Tests;

/// <summary>Marca un método estático como prueba.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class TestAttribute : Attribute;

public sealed class AssertionException(string message) : Exception(message);

public static class Assert
{
    public static void True(bool condition, string what)
    {
        if (!condition) throw new AssertionException(what);
    }

    public static void Equal<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new AssertionException($"{what}: se esperaba «{expected}» y llegó «{actual}»");
    }
}

/// <summary>Busca los métodos [Test] de este ensamblado, los ejecuta y resume los resultados.</summary>
public static class TestRunner
{
    public static int Main(string[] args)
    {
        var filter = args.FirstOrDefault();
        var tests = typeof(TestRunner).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Where(m => m.GetCustomAttribute<TestAttribute>() is not null)
            .Where(m => filter is null || $"{m.DeclaringType!.Name}.{m.Name}".Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(m => m.DeclaringType!.Name).ThenBy(m => m.Name)
            .ToList();

        int failed = 0;
        foreach (var test in tests)
        {
            var name = $"{test.DeclaringType!.Name}.{test.Name}";
            try
            {
                var result = test.Invoke(null, null);
                if (result is Task task) task.GetAwaiter().GetResult();
                Console.WriteLine($"  ✓ {name}");
            }
            catch (Exception ex)
            {
                failed++;
                var inner = ex is TargetInvocationException { InnerException: { } i } ? i : ex;
                Console.WriteLine($"  ✗ {name}: {inner.Message}");
                if (inner is not AssertionException) Console.WriteLine(inner.StackTrace);
            }
        }
        Console.WriteLine();
        Console.WriteLine(failed == 0 ? $"{tests.Count} pruebas, todas correctas." : $"{failed} de {tests.Count} pruebas fallaron.");
        TestFiles.Cleanup();
        return failed == 0 ? 0 : 1;
    }
}
