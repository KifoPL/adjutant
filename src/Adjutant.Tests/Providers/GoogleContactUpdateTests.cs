using Adjutant.Core.Providers;
using Google.Apis.PeopleService.v1.Data;

namespace Adjutant.Tests.Providers;

/// <summary>
/// Google replaces a whole name or organization list on update, so the parts that the caller
/// didn't give have to come from the current contact.
/// </summary>
[TestClass]
public class GoogleContactUpdateTests
{
    private static FieldMetadata From(string source) => new() { Source = new Source { Type = source } };

    private static Person RobertSmith() => new()
    {
        Names =
        [
            new Name { GivenName = "Bobby", FamilyName = "Profile", Metadata = From("PROFILE") },
            new Name
            {
                GivenName = "Robert", MiddleName = "J.", FamilyName = "Smith", DisplayName = "Robert J. Smith",
                UnstructuredName = "Robert J. Smith", Metadata = From("CONTACT")
            }
        ],
        Organizations =
        [
            new Organization { Name = "Contoso", Title = "Engineer", Department = "R&D", Metadata = From("CONTACT") },
            new Organization { Name = "Fabrikam", Title = "Advisor", Metadata = From("CONTACT") }
        ]
    };

    [TestMethod]
    public void GivenNameOnly_KeepsTheRestOfTheName()
    {
        var name = GoogleProviderService.MergeName(RobertSmith(), null, "Bob", null);

        Assert.AreEqual("Bob", name.GivenName);
        Assert.AreEqual("J.", name.MiddleName);
        Assert.AreEqual("Smith", name.FamilyName);
        Assert.IsNull(name.UnstructuredName);
    }

    [TestMethod]
    public void SurnameOnly_KeepsTheGivenName()
    {
        var name = GoogleProviderService.MergeName(RobertSmith(), null, null, "Jones");

        Assert.AreEqual("Robert", name.GivenName);
        Assert.AreEqual("Jones", name.FamilyName);
    }

    [TestMethod]
    public void DisplayNameOnly_IsSentAsTheFreeFormName()
    {
        var name = GoogleProviderService.MergeName(RobertSmith(), "Bob Jones", null, null);

        Assert.AreEqual("Bob Jones", name.UnstructuredName);
        Assert.IsNull(name.GivenName);
        Assert.IsNull(name.FamilyName);
    }

    [TestMethod]
    public void AContactWithoutAName_GetsTheGivenPart() =>
        Assert.AreEqual("Bob", GoogleProviderService.MergeName(new Person(), null, "Bob", null).GivenName);

    [TestMethod]
    public void JobTitleOnly_KeepsTheCompanyAndTheOtherOrganizations()
    {
        var organizations = GoogleProviderService.MergeOrganizations(RobertSmith(), "Manager", null);

        CollectionAssert.AreEqual(new[] { "Contoso", "Fabrikam" }, organizations.Select(o => o.Name).ToArray());
        CollectionAssert.AreEqual(new[] { "Manager", "Advisor" }, organizations.Select(o => o.Title).ToArray());
        Assert.AreEqual("R&D", organizations[0].Department);
    }

    [TestMethod]
    public void CompanyOnly_KeepsTheJobTitle()
    {
        var organizations = GoogleProviderService.MergeOrganizations(RobertSmith(), null, "Northwind");

        Assert.AreEqual("Northwind", organizations[0].Name);
        Assert.AreEqual("Engineer", organizations[0].Title);
    }

    [TestMethod]
    public void AContactWithoutAnOrganization_GetsOne() =>
        Assert.AreEqual("Contoso", GoogleProviderService.MergeOrganizations(new Person(), null, "Contoso").Single().Name);
}
