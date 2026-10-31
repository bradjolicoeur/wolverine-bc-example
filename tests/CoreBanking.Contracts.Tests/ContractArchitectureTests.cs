using System.Xml.Linq;
using CoreBanking.Contracts.Abstractions;
using Wolverine;
using Wolverine.Attributes;
using Xunit;

namespace CoreBanking.Contracts.Tests;

public class ContractArchitectureTests
{
    [Fact]
    public void Shared_kernel_contains_only_serialization_policy_and_metadata_interface_not_messages()
    {
        var assembly = typeof(ContractSerialization).Assembly;
        Assert.Equal(new[] { typeof(ContractSerialization), typeof(IIntegrationMessageV1) }.OrderBy(type => type.Name),
            assembly.GetTypes().OrderBy(type => type.Name));
        Assert.All(assembly.GetTypes(), type =>
        {
            Assert.True(type.IsInterface || type.IsAbstract && type.IsSealed);
            Assert.Equal(assembly.GetName().Name, type.Namespace);
        });
        Assert.DoesNotContain(assembly.GetReferencedAssemblies(), reference => reference.Name!.StartsWith("Wolverine", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(ContractCatalog.Messages), MemberType = typeof(ContractCatalog))]
    public void Messages_live_in_their_publisher_or_handler_assembly_and_keep_their_wire_identity(string owner, string name, bool isEvent)
    {
        var type = ContractCatalog.Find(owner, name);
        var assemblyName = $"CoreBanking.{owner}.Contracts";
        Assert.Equal(assemblyName, type.Assembly.GetName().Name);
        Assert.Equal(name.EndsWith("V1", StringComparison.Ordinal) ? assemblyName + ".V1" : assemblyName, type.Namespace);
        if (isEvent)
            Assert.Matches("(Opened|Frozen|Posted|Requested|Changed|Eligible|Ineligible|Published|Retired|Accrued|Assessed|Completed|Closed|Available)(V1)?$", name);

        var legacyIdentity = name == "EndOfDayRunRequested" ? "CoreBanking.Finance.Service." + name
            : "CoreBanking.Contracts." + (name.EndsWith("V1", StringComparison.Ordinal) ? "V1." : "") + name;
        var message = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
        Assert.Equal(legacyIdentity, new Envelope(message).MessageType);
    }

    [Fact]
    public void Ownership_ledger_covers_every_message_in_every_contract_assembly()
    {
        foreach (var (owner, assembly) in ContractCatalog.Assemblies)
        {
            var expected = ContractCatalog.Messages.Where(row => (string)row[0] == owner).Select(row => (string)row[1]).Order();
            var valueObjects = owner switch
            {
                "Products" => new[] { "ProductFeeRuleV1" },
                "Accounts" => new[] { "AccountProductTermsSnapshotV1", "AccountProductFeeRuleV1" },
                _ => Array.Empty<string>()
            };
            var staticHelpers = owner == "Accruals"
                ? new[] { typeof(CoreBanking.Accruals.Contracts.AccrualIdentity),
                    typeof(CoreBanking.Accruals.Contracts.V1.PeriodCapitalizationIdentity) }
                : Array.Empty<Type>();
            Assert.All(staticHelpers, type =>
            {
                Assert.Equal(assembly, type.Assembly);
                Assert.True(type.IsAbstract && type.IsSealed, $"{type.Name} must remain a static helper.");
                Assert.False(Attribute.IsDefined(type, typeof(MessageIdentityAttribute)));
                Assert.False(typeof(IIntegrationMessageV1).IsAssignableFrom(type));
            });
            Assert.Equal(expected.Concat(valueObjects).Concat(staticHelpers.Select(type => type.Name)).Order(),
                assembly.GetExportedTypes().Select(type => type.Name).Order());
        }
    }

    [Fact]
    public void Contracts_have_no_persistence_service_or_other_context_dependencies()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "CoreBanking.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var assemblies = ContractCatalog.Assemblies.Values.Append(typeof(ContractSerialization).Assembly);
        foreach (var assembly in assemblies)
        {
            var name = assembly.GetName().Name!;
            var references = assembly.GetReferencedAssemblies().Select(reference => reference.Name!).ToArray();
            Assert.All(references, reference => Assert.True(reference.StartsWith("System.", StringComparison.Ordinal)
                || reference == "Wolverine" || reference == "CoreBanking.Contracts.Abstractions", $"{name} references {reference}"));

            var project = XDocument.Load(Path.Combine(root.FullName, "src", name, name + ".csproj"));
            Assert.All(project.Descendants("ProjectReference"), reference =>
                Assert.Equal("../CoreBanking.Contracts.Abstractions/CoreBanking.Contracts.Abstractions.csproj", reference.Attribute("Include")?.Value));
            Assert.All(project.Descendants("PackageReference"), reference => Assert.Equal("WolverineFx", reference.Attribute("Include")?.Value));
        }
    }
}
