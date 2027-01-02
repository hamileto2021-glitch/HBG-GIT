using System.Reflection;

var assembly = Assembly.Load("CSM.Infrastructure.Tests");

var testClassNames = new[]
{
    "ProductionConfigurationValidatorTests",
    "TrustedReverseProxyTests",
    "DataProtectionSecurityTests",
    "ServiceHealthTests",
    "DatabaseStartupPolicyTests",
    "SubscriptionPaymentGatewayRegistryTests",
        "SubscriptionOnlinePaymentServiceTests",
    "SubscriptionCheckoutServiceTests",
    "SubscriptionAccessEvaluatorTests",
    "SubscriptionAccessMiddlewareTests",
    "SubscriptionsControllerTests",
    "AvailableSubscriptionPlansControllerTests",
    "SubscriptionCatalogControllerTests",
    "SubscriptionCatalogDiagnosticsControllerTests",
    "SubscriptionPaymentReviewServiceTests",
    "SubscriptionPaymentReviewControllerTests",
    "SubscriptionPaymentServiceTests",
    "CustomerManualPaymentServiceTests",
    "CustomerOnboardingServiceTests",
    "CustomerSubscriptionWebServiceTests",
    "SubscriptionPaymentReviewWebServiceTests",
    "MfaTests",
    "PrivacyScopeTests",
    "GmailLinkTests",
    "GmailRecoveryTests",
    "GoogleIdentityTests",
    "RecoveryDisplayTests",
    "CompanySiteAuthorizationTests",
    "CompanyOperationsIntegrationTests"
};

var testClasses = assembly.GetTypes()
    .Where(t => testClassNames.Contains(t.Name))
    .ToArray();

var passed = 0;
var failed = 0;

foreach (var testClass in testClasses)
{
    Console.WriteLine($"\n--- {testClass.Name} ---");

    foreach (var method in testClass.GetMethods(
        BindingFlags.Public | BindingFlags.Instance))
    {
        var attributes = method.GetCustomAttributesData();

        var isFact = attributes.Any(
            a => a.AttributeType.FullName == "Xunit.FactAttribute");

        var isTheory = attributes.Any(
            a => a.AttributeType.FullName == "Xunit.TheoryAttribute");

        if (!isFact && !isTheory)
            continue;

        var cases = new List<object?[]>();

        if (isFact)
        {
            cases.Add(Array.Empty<object?>());
        }
        else
        {
            foreach (var data in attributes.Where(
                a => a.AttributeType.FullName == "Xunit.InlineDataAttribute"))
            {
                var raw = data.ConstructorArguments;

                var values = raw.Count == 1 &&
                    raw[0].Value is IReadOnlyCollection<CustomAttributeTypedArgument> collection
                        ? collection.Select(x => x.Value).ToArray()
                        : raw.Select(x => x.Value).ToArray();

                var converted = values.Select((value, i) =>
                {
                    var targetType = method.GetParameters()[i].ParameterType;

                    if (!targetType.IsEnum || value is null)
                        return value;

                    if (targetType.IsInstanceOfType(value))
                        return value;

                    var underlying = Enum.GetUnderlyingType(targetType);
                    var numericValue = Convert.ChangeType(value, underlying);

                    return Enum.ToObject(targetType, numericValue!);
                }).ToArray();

                cases.Add(converted);
            }
        }

        foreach (var testCase in cases)
        {
            var label = $"{testClass.Name}.{method.Name}" +
                (testCase.Length == 0
                    ? ""
                    : $" ({string.Join(", ", testCase)})");

            try
            {
                var instance = Activator.CreateInstance(testClass)!;

                try
                {
                    if (instance is Xunit.IAsyncLifetime lifetime)
                        await lifetime.InitializeAsync();

                    var result = method.Invoke(instance, testCase);

                    if (result is Task task)
                        await task;
                }
                finally
                {
                    if (instance is Xunit.IAsyncLifetime lifetime)
                        await lifetime.DisposeAsync();
                    else if (instance is IAsyncDisposable asyncDisposable)
                        await asyncDisposable.DisposeAsync();
                    else if (instance is IDisposable disposable)
                        disposable.Dispose();
                }

                Console.WriteLine($"PASS: {label}");
                passed++;
            }
            catch (Exception ex)
            {
                var error = ex is TargetInvocationException tie
                    ? tie.InnerException ?? tie
                    : ex;

                Console.WriteLine($"FAIL: {label}");
                Console.WriteLine(error);
                failed++;
            }
        }
    }
}

Console.WriteLine($"\nResults: {passed} passed, {failed} failed.");

if (failed > 0 || passed == 0 || testClasses.Length != testClassNames.Length)
    Environment.ExitCode = 1;
