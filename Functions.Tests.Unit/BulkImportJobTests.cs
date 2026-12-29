namespace Functions.Tests.Unit;

using System.Collections.Specialized;
using System.Data;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Azure;
using Azure.Messaging.ServiceBus;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Functions.Churches;
using Functions.Churches.Import;
using Functions.Tests.Unit.TestSupport;
using Microsoft.Extensions.Azure;
using Moq;
using static Functions.Tests.Unit.BulkImportFixtureConstants;
using static Functions.Tests.Unit.NormalizerFixtureConstants;
using static Shared.Testing.Generated;

[Trait("Category", "Unit")]
public sealed class BulkImportJobTests
{
    public static TheoryData<string, string> OsmStateSpellings() => new()
    {
        { ColoradoCode, ColoradoCode },
        { ColoradoCode.ToLowerInvariant(), ColoradoCode },
        { OhioName, OhioCode },
        { LowercaseTexasName, TexasCode },
        { WestVirginiaInformalAbbreviation, WestVirginiaCode },
        { $"-{IllinoisCode}", IllinoisCode },
    };

    public static TheoryData<string?, int> NteeCodesAndTheirWorshipStyles() => new()
    {
        { null, ChurchWorshipStyles.Unknown },
        { NonLiturgicalNteeCode, ChurchWorshipStyles.Unknown },
        { NteeCodes.Protestant, ChurchWorshipStyles.Unknown },
        { NteeCodes.RomanCatholic, ChurchWorshipStyles.Liturgical },
        { UnmappedNteeCode, ChurchWorshipStyles.Unknown },
    };

    public static TheoryData<string?, string?> NteeCodesAndTheirDenominations() => new()
    {
        { NteeCodes.RomanCatholic, ChurchDenominations.RomanCatholic },
        { NteeCodes.RomanCatholic.ToLowerInvariant(), ChurchDenominations.RomanCatholic },
        { NteeCodes.Protestant, null },
        { NonLiturgicalNteeCode, null },
        { null, null },
    };

    public static TheoryData<string?, string?> OsmDenominationSlugsAndTheirNames() => new()
    {
        { OsmDenominationSlugs.RomanCatholic, ChurchDenominations.RomanCatholic },
        { OsmDenominationSlugs.Catholic, ChurchDenominations.RomanCatholic },
        { OsmDenominationSlugs.Baptist, ChurchDenominations.Baptist },
        { OsmDenominationSlugs.Lutheran.ToUpperInvariant(), ChurchDenominations.Lutheran },
        { NewDenominationName(), null },
        { null, null },
    };

    [Fact]
    public void ParseIrsCsv_SingleRow_MapsNameStreetCityStateZip()
    {
        // Arrange
        var importedName = NewChurchName();
        var importedStreet = NewStreet();
        var importedCity = NewCity();
        var importedState = NewStateCodeText();
        var importedZip = NewZip();
        var csv = IrsCsv(
            [IrsCsvColumns.Name, IrsCsvColumns.Street, IrsCsvColumns.City, IrsCsvColumns.State, IrsCsvColumns.Zip, IrsCsvColumns.NteeCode],
            [[importedName, importedStreet, importedCity, importedState, importedZip, NonLiturgicalNteeCode]]);

        // Act
        var results = BulkImportJob.ParseIrsCsv(csv).ToList();

        // Assert
        var record = Assert.Single(results);
        Assert.Equal(importedName, record.CanonicalName);
        Assert.Equal(importedStreet, record.Street);
        Assert.Equal(importedCity, record.City);
        Assert.Equal(importedState, record.State);
        Assert.Equal(importedZip, record.Zip);
        Assert.Equal(ChurchWorshipStyles.Unknown, record.WorshipStyle);
        Assert.Equal(ChurchImportConfidence.Irs, record.Confidence);
    }

    [Fact]
    public void ParseIrsCsv_WithLatLonColumns_CarriesPreGeocodedCoordinates()
    {
        // Arrange
        var preGeocodedLatitude = NewGeocodedLatitude();
        var preGeocodedLongitude = NewGeocodedLongitude();
        var csv = IrsCsv(
            [IrsCsvColumns.Name, IrsCsvColumns.State, IrsCsvColumns.NteeCode, IrsCsvColumns.Latitude, IrsCsvColumns.Longitude],
            [[NewChurchName(), NewStateCodeText(), NonLiturgicalNteeCode, Decimal(preGeocodedLatitude), Decimal(preGeocodedLongitude)]]);

        // Act
        var results = BulkImportJob.ParseIrsCsv(csv).ToList();

        // Assert
        Assert.Equal(preGeocodedLatitude, results[0].Latitude);
        Assert.Equal(preGeocodedLongitude, results[0].Longitude);
    }

    [Fact]
    public void ParseIrsCsv_BlankLatLon_LeavesCoordinatesNull()
    {
        // Arrange
        var csv = IrsCsv(
            [IrsCsvColumns.Name, IrsCsvColumns.State, IrsCsvColumns.Latitude, IrsCsvColumns.Longitude],
            [[NewChurchName(), NewStateCodeText(), Generated.NewBlank(), Generated.NewBlank()]]);

        // Act
        var results = BulkImportJob.ParseIrsCsv(csv).ToList();

        // Assert
        Assert.Null(results[0].Latitude);
        Assert.Null(results[0].Longitude);
    }

    [Fact]
    public void ParseCoordinates_ReturnsBothValues_ForAWellFormedPair()
    {
        // Arrange
        var latitude = NewGeocodedLatitude();
        var longitude = NewGeocodedLongitude();

        // Act
        var (parsedLatitude, parsedLongitude) = BulkImportJob.ParseCoordinates(
            latitude.ToString(CultureInfo.InvariantCulture),
            longitude.ToString(CultureInfo.InvariantCulture));

        // Assert
        Assert.Equal(latitude, parsedLatitude);
        Assert.Equal(longitude, parsedLongitude);
    }

    [Fact]
    public void ParseCoordinates_RejectsTheNullIsland_BecauseZeroZeroMeansUnsetRatherThanTheGulfOfGuinea()
    {
        // Act
        var (latitude, longitude) = BulkImportJob.ParseCoordinates(ZeroCoordinate, ZeroCoordinate);

        // Assert
        Assert.Null(latitude);
        Assert.Null(longitude);
    }

    [Fact]
    public void ParseCoordinates_RejectsAPairTheSourceLeftBlank()
    {
        // Act
        var (latitude, longitude) = BulkImportJob.ParseCoordinates(Generated.NewBlank(), Generated.NewBlank());

        // Assert
        Assert.Null(latitude);
        Assert.Null(longitude);
    }

    [Fact]
    public void ParseCoordinates_RejectsThePair_WhenOnlyTheLatitudeIsNonNumeric()
    {
        // Arrange
        var nonNumericLatitude = Generated.NewLettersOnlyToken();

        // Act
        var (latitude, longitude) = BulkImportJob.ParseCoordinates(
            nonNumericLatitude,
            NewGeocodedLongitude().ToString(CultureInfo.InvariantCulture));

        // Assert
        Assert.Null(latitude);
        Assert.Null(longitude);
    }

    [Fact]
    public void ParseIrsCsv_RomanCatholicNteeCode_MapsToLiturgicalWorshipStyle()
    {
        // Arrange
        var csv = IrsCsv(
            [IrsCsvColumns.Name, IrsCsvColumns.State, IrsCsvColumns.NteeCode],
            [[NewChurchName(), NewStateCodeText(), NteeCodes.RomanCatholic]]);

        // Act
        var results = BulkImportJob.ParseIrsCsv(csv).ToList();

        // Assert
        Assert.Equal(ChurchWorshipStyles.Liturgical, results[0].WorshipStyle);
    }

    [Fact]
    public void ParseIrsCsv_MissingNameColumn_SkipsRow()
    {
        // Arrange
        var csv = IrsCsv([IrsCsvColumns.Name, IrsCsvColumns.State], [[Generated.NewBlank(), NewStateCodeText()]]);

        // Act
        var results = BulkImportJob.ParseIrsCsv(csv).ToList();

        // Assert
        Assert.Empty(results);
    }

    [Fact]
    public void ParseIrsCsv_MissingStateColumn_SkipsRow()
    {
        // Arrange
        var csv = IrsCsv([IrsCsvColumns.Name, IrsCsvColumns.State], [[NewChurchName(), Generated.NewBlank()]]);

        // Act
        var results = BulkImportJob.ParseIrsCsv(csv).ToList();

        // Assert
        Assert.Empty(results);
    }

    [Fact]
    public void ParseIrsCsv_EmptyCsv_YieldsNothing()
    {
        // Act
        var results = BulkImportJob.ParseIrsCsv(IrsCsv([], [])).ToList();

        // Assert
        Assert.Empty(results);
    }

    [Fact]
    public void ParseIrsCsv_HeaderOnly_YieldsNothing()
    {
        // Arrange
        var headerOnlyCsv = IrsCsv([IrsCsvColumns.Name, IrsCsvColumns.State, IrsCsvColumns.NteeCode], []);

        // Act
        var results = BulkImportJob.ParseIrsCsv(headerOnlyCsv).ToList();

        // Assert
        Assert.Empty(results);
    }

    [Fact]
    public void ParseIrsCsv_MultipleRows_ParsesAll()
    {
        // Arrange
        var firstImportedName = NewChurchName();
        var secondImportedName = NewChurchName();
        IReadOnlyList<IReadOnlyList<string>> importedRows =
        [
            [firstImportedName, NewStateCodeText(), NonLiturgicalNteeCode],
            [secondImportedName, NewStateCodeText(), NonLiturgicalNteeCode],
        ];
        var csv = IrsCsv([IrsCsvColumns.Name, IrsCsvColumns.State, IrsCsvColumns.NteeCode], importedRows);

        // Act
        var results = BulkImportJob.ParseIrsCsv(csv).ToList();

        // Assert
        Assert.Equal([firstImportedName, secondImportedName], results.Select(result => result.CanonicalName));
    }

    [Fact]
    public void ParseOsm_SingleElement_MapsAllAddressFields()
    {
        // Arrange
        var importedName = NewChurchName();
        var importedStreet = NewStreetName();
        var importedCity = NewCity();
        var importedState = NewStateCodeText();
        var importedZip = NewZip();
        var importedPhone = NewPhoneNumber();
        var importedWebsite = NewWebsite();
        var importedEmail = NewEmailAddress();
        var tags = AddressTags(importedName, importedCity, importedState, importedZip);
        tags[OsmTags.Street] = importedStreet;
        tags[OsmTags.Phone] = importedPhone;
        tags[OsmTags.Website] = importedWebsite;
        tags[OsmTags.Email] = importedEmail;

        // Act
        var results = BulkImportJob.ParseOsm(OsmDocument(OsmElement(tags))).ToList();

        // Assert
        var record = Assert.Single(results);
        Assert.Equal(importedName, record.CanonicalName);
        Assert.Equal(importedStreet, record.Street);
        Assert.Equal(importedCity, record.City);
        Assert.Equal(importedState, record.State);
        Assert.Equal(importedZip, record.Zip);
        Assert.Equal(importedPhone, record.PhoneNumber);
        Assert.Equal(importedWebsite, record.Website);
        Assert.Equal(importedEmail, record.EmailAddress);
        Assert.Equal(ChurchImportConfidence.Osm, record.Confidence);
    }

    [Fact]
    public void ParseOsm_BlankEmailTag_NormalizesToNull()
    {
        // Arrange
        var tags = AddressTags(NewChurchName(), NewCity(), NewStateCodeText(), NewZip());
        tags[OsmTags.Email] = Generated.NewBlankRun();

        // Act
        var results = BulkImportJob.ParseOsm(OsmDocument(OsmElement(tags))).ToList();

        // Assert
        Assert.Null(results[0].EmailAddress);
    }

    [Fact]
    public void ParseOsm_ElementMissingName_SkipsRow()
    {
        // Arrange
        var tags = AddressTags(NewChurchName(), NewCity(), NewStateCodeText(), NewZip());
        tags.Remove(OsmTags.Name);

        // Act
        var results = BulkImportJob.ParseOsm(OsmDocument(OsmElement(tags))).ToList();

        // Assert
        Assert.Empty(results);
    }

    [Fact]
    public void ParseOsm_ElementMissingState_SkipsRow()
    {
        // Arrange
        var tags = AddressTags(NewChurchName(), NewCity(), NewStateCodeText(), NewZip());
        tags.Remove(OsmTags.State);

        // Act
        var results = BulkImportJob.ParseOsm(OsmDocument(OsmElement(tags))).ToList();

        // Assert
        Assert.Empty(results);
    }

    [Fact]
    public void ParseOsm_ElementMissingCity_SkipsRow()
    {
        // Arrange
        var tags = AddressTags(NewChurchName(), NewCity(), NewStateCodeText(), NewZip());
        tags.Remove(OsmTags.City);

        // Act
        var results = BulkImportJob.ParseOsm(OsmDocument(OsmElement(tags))).ToList();

        // Assert
        Assert.Empty(results);
    }

    [Fact]
    public void ParseOsm_ElementMissingPostcode_SkipsRow()
    {
        // Arrange
        var tags = AddressTags(NewChurchName(), NewCity(), NewStateCodeText(), NewZip());
        tags.Remove(OsmTags.Postcode);

        // Act
        var results = BulkImportJob.ParseOsm(OsmDocument(OsmElement(tags))).ToList();

        // Assert
        Assert.Empty(results);
    }

    [Fact]
    public void ParseOsm_ElementMissingTags_SkipsRow()
    {
        // Arrange
        var elementWithoutTags = new Dictionary<string, object>();

        // Act
        var results = BulkImportJob.ParseOsm(OsmDocument(elementWithoutTags)).ToList();

        // Assert
        Assert.Empty(results);
    }

    [Fact]
    public void ParseOsm_NoElementsKey_YieldsNothing()
    {
        // Arrange
        var documentWithoutElements = JsonSerializer.Serialize(new Dictionary<string, object>());

        // Act
        var results = BulkImportJob.ParseOsm(documentWithoutElements).ToList();

        // Assert
        Assert.Empty(results);
    }

    [Fact]
    public void ParseOsm_NodeWithLatLon_PopulatesNativeCoordinates()
    {
        // Arrange
        var nodeLatitude = NewGeocodedLatitude();
        var nodeLongitude = NewGeocodedLongitude();
        var tags = AddressTags(NewChurchName(), NewCity(), NewStateCodeText(), NewZip());
        var node = OsmElement(tags);
        node[OsmTags.Latitude] = nodeLatitude;
        node[OsmTags.Longitude] = nodeLongitude;

        // Act
        var record = Assert.Single(BulkImportJob.ParseOsm(OsmDocument(node)).ToList());

        // Assert
        Assert.Equal(nodeLatitude, record.Latitude);
        Assert.Equal(nodeLongitude, record.Longitude);
    }

    [Fact]
    public void ParseOsm_WayWithCenter_PopulatesNativeCoordinates()
    {
        // Arrange
        var centerLatitude = NewGeocodedLatitude();
        var centerLongitude = NewGeocodedLongitude();
        var tags = AddressTags(NewChurchName(), NewCity(), NewStateCodeText(), NewZip());
        var way = OsmElement(tags);
        way[OsmTags.Center] = new Dictionary<string, decimal>
        {
            [OsmTags.Latitude] = centerLatitude,
            [OsmTags.Longitude] = centerLongitude,
        };

        // Act
        var record = Assert.Single(BulkImportJob.ParseOsm(OsmDocument(way)).ToList());

        // Assert
        Assert.Equal(centerLatitude, record.Latitude);
        Assert.Equal(centerLongitude, record.Longitude);
    }

    [Fact]
    public void ParseOsm_NoCoordinates_LeavesCoordinatesNull()
    {
        // Arrange
        var tags = AddressTags(NewChurchName(), NewCity(), NewStateCodeText(), NewZip());

        // Act
        var record = Assert.Single(BulkImportJob.ParseOsm(OsmDocument(OsmElement(tags))).ToList());

        // Assert
        Assert.Null(record.Latitude);
        Assert.Null(record.Longitude);
    }

    [Fact]
    public void ParseOsm_MultiValuePhone_KeepsOnlyFirstNumber()
    {
        // Arrange
        var preferredPhone = NewPhoneNumber();
        var secondaryPhone = NewPhoneNumber();
        var tags = AddressTags(NewChurchName(), NewCity(), NewStateCodeText(), NewZip());
        tags[OsmTags.Phone] = string.Join(BulkImportJob.MultiValueSeparator, preferredPhone, secondaryPhone);

        // Act
        var record = Assert.Single(BulkImportJob.ParseOsm(OsmDocument(OsmElement(tags))).ToList());

        // Assert
        Assert.Equal(preferredPhone, record.PhoneNumber);
    }

    [Fact]
    public void ParseOsm_OverlongSinglePhone_DropsPhone()
    {
        // Arrange
        var overlongPhone = new string('9', BulkImportJob.MaxPhoneLength + 1);
        var tags = AddressTags(NewChurchName(), NewCity(), NewStateCodeText(), NewZip());
        tags[OsmTags.Phone] = overlongPhone;

        // Act
        var record = Assert.Single(BulkImportJob.ParseOsm(OsmDocument(OsmElement(tags))).ToList());

        // Assert
        Assert.Null(record.PhoneNumber);
    }

    [Fact]
    public void ParseOsm_MultiValueName_PrefersLatinSegment_TranslationFirst()
    {
        // Arrange
        var latinName = NewChurchName();
        var nonLatinName = NewNonLatinChurchName();
        var tags = AddressTags(string.Join(BulkImportJob.MultiValueSeparator, nonLatinName, latinName), NewCity(), NewStateCodeText(), NewZip());

        // Act
        var record = Assert.Single(BulkImportJob.ParseOsm(OsmDocument(OsmElement(tags))).ToList());

        // Assert
        Assert.Equal(latinName, record.CanonicalName);
    }

    [Fact]
    public void ParseOsm_MultiValueName_PrefersLatinSegment_TranslationSecond()
    {
        // Arrange
        var latinName = NewChurchName();
        var nonLatinName = NewNonLatinChurchName();
        var tags = AddressTags(string.Join(BulkImportJob.MultiValueSeparator, latinName, nonLatinName), NewCity(), NewStateCodeText(), NewZip());

        // Act
        var record = Assert.Single(BulkImportJob.ParseOsm(OsmDocument(OsmElement(tags))).ToList());

        // Assert
        Assert.Equal(latinName, record.CanonicalName);
    }

    [Fact]
    public void ParseOsm_MultiValueName_BothAscii_KeepsFirstSegment()
    {
        // Arrange
        var firstAsciiName = NewChurchName();
        var secondAsciiName = NewChurchName();
        var tags = AddressTags(string.Join(BulkImportJob.MultiValueSeparator, firstAsciiName, secondAsciiName), NewCity(), NewStateCodeText(), NewZip());

        // Act
        var record = Assert.Single(BulkImportJob.ParseOsm(OsmDocument(OsmElement(tags))).ToList());

        // Assert
        Assert.Equal(firstAsciiName, record.CanonicalName);
    }

    [Fact]
    public void ParseOsm_MultiValueName_TrailingEmptySegment_KeepsOnlyNonEmpty()
    {
        // Arrange
        var onlyPopulatedName = NewChurchName();
        var tags = AddressTags(onlyPopulatedName + BulkImportJob.MultiValueSeparator, NewCity(), NewStateCodeText(), NewZip());

        // Act
        var record = Assert.Single(BulkImportJob.ParseOsm(OsmDocument(OsmElement(tags))).ToList());

        // Assert
        Assert.Equal(onlyPopulatedName, record.CanonicalName);
    }

    [Fact]
    public void ParseOsm_HouseNumberAndStreet_CombinesIntoStreet()
    {
        // Arrange
        var houseNumber = NewHouseNumber();
        var streetName = NewStreetName();
        var tags = AddressTags(NewChurchName(), NewCity(), NewStateCodeText(), NewZip());
        tags[OsmTags.HouseNumber] = houseNumber;
        tags[OsmTags.Street] = streetName;

        // Act
        var record = Assert.Single(BulkImportJob.ParseOsm(OsmDocument(OsmElement(tags))).ToList());

        // Assert
        Assert.Equal($"{houseNumber} {streetName}", record.Street);
    }

    [Fact]
    public void ParseOsm_DenominationTag_MapsToCanonicalName()
    {
        // Arrange
        var tags = AddressTags(NewChurchName(), NewCity(), NewStateCodeText(), NewZip());
        tags[OsmTags.Denomination] = OsmDenominationSlugs.Baptist;

        // Act
        var record = Assert.Single(BulkImportJob.ParseOsm(OsmDocument(OsmElement(tags))).ToList());

        // Assert
        Assert.Equal(ChurchDenominations.Baptist, record.DenominationName);
    }

    [Theory]
    [MemberData(nameof(OsmStateSpellings))]
    public void ParseOsm_NormalizesState(string osmState, string expectedCode)
    {
        // Arrange
        var tags = AddressTags(NewChurchName(), NewCity(), osmState, NewZip());

        // Act
        var record = Assert.Single(BulkImportJob.ParseOsm(OsmDocument(OsmElement(tags))).ToList());

        // Assert
        Assert.Equal(expectedCode, record.State);
    }

    [Fact]
    public void ParseOsm_UnrecognizedState_SkipsRow()
    {
        // Arrange
        var unrecognizedState = $"State{Guid.NewGuid():N}";
        var tags = AddressTags(NewChurchName(), NewCity(), unrecognizedState, NewZip());

        // Act
        var results = BulkImportJob.ParseOsm(OsmDocument(OsmElement(tags))).ToList();

        // Assert
        Assert.Empty(results);
    }

    [Fact]
    public void ParseIrsCsv_RomanCatholicNteeCode_SetsRomanCatholicDenomination()
    {
        // Arrange
        var csv = IrsCsv(
            [IrsCsvColumns.Name, IrsCsvColumns.State, IrsCsvColumns.NteeCode],
            [[NewChurchName(), NewStateCodeText(), NteeCodes.RomanCatholic]]);

        // Act
        var record = Assert.Single(BulkImportJob.ParseIrsCsv(csv).ToList());

        // Assert
        Assert.Equal(ChurchDenominations.RomanCatholic, record.DenominationName);
    }

    [Theory]
    [MemberData(nameof(NteeCodesAndTheirWorshipStyles))]
    public void NteeToWorshipStyle_VariousCodes_ReturnsExpected(string? ntee, int expected)
    {
        // Act
        var worshipStyle = BulkImportJob.NteeToWorshipStyle(ntee);

        // Assert
        Assert.Equal(expected, worshipStyle);
    }

    [Fact]
    public void NteeToWorshipStyle_BlankCode_ReturnsUnknown()
    {
        // Arrange
        var blankNteeCode = Generated.NewBlank();

        // Act
        var worshipStyle = BulkImportJob.NteeToWorshipStyle(blankNteeCode);

        // Assert
        Assert.Equal(ChurchWorshipStyles.Unknown, worshipStyle);
    }

    [Theory]
    [MemberData(nameof(NteeCodesAndTheirDenominations))]
    public void NteeToDenomination_VariousCodes_ReturnsExpected(string? ntee, string? expected)
    {
        // Act
        var denomination = BulkImportJob.NteeToDenomination(ntee);

        // Assert
        Assert.Equal(expected, denomination);
    }

    [Theory]
    [MemberData(nameof(OsmDenominationSlugsAndTheirNames))]
    public void OsmDenominationToName_VariousSlugs_ReturnsExpected(string? slug, string? expected)
    {
        // Act
        var denominationName = BulkImportJob.OsmDenominationToName(slug);

        // Assert
        Assert.Equal(expected, denominationName);
    }

    [Fact]
    public void ParseIrsCsv_WithNtee_EmitsNteeAttribute()
    {
        // Arrange
        var csv = IrsCsv(
            [IrsCsvColumns.Name, IrsCsvColumns.State, IrsCsvColumns.NteeCode],
            [[NewChurchName(), NewStateCodeText(), NonLiturgicalNteeCode]]);

        // Act
        var record = Assert.Single(BulkImportJob.ParseIrsCsv(csv).ToList());

        // Assert
        var attribute = Assert.Single(record.Attributes);
        Assert.Equal(ChurchAttributeKeys.NteeCode, attribute.Key);
        Assert.Equal(NonLiturgicalNteeCode, attribute.Value);
        Assert.Equal(ChurchImportSources.Irs, attribute.Source);
    }

    [Fact]
    public void ParseOsm_WithTags_EmitsSourceAttributes()
    {
        // Arrange
        var tags = AddressTags(NewChurchName(), NewCity(), NewStateCodeText(), NewZip());
        tags[OsmTags.Denomination] = OsmDenominationSlugs.Baptist;
        tags[OsmTags.Website] = NewWebsite();

        // Act
        var record = Assert.Single(BulkImportJob.ParseOsm(OsmDocument(OsmElement(tags))).ToList());

        // Assert
        Assert.Contains(record.Attributes, a =>
            string.Equals(a.Key, ChurchAttributeKeys.Denomination, StringComparison.Ordinal)
            && string.Equals(a.Source, ChurchImportSources.Osm, StringComparison.Ordinal));
        Assert.Contains(record.Attributes, a =>
            string.Equals(a.Key, ChurchAttributeKeys.Website, StringComparison.Ordinal)
            && string.Equals(a.Source, ChurchImportSources.Osm, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Run_MissingBlobPath_ReturnsBadRequest()
    {
        // Arrange
        var (worker, _) = BuildWorker(new FakeDbConnection(), blobContent: null);
        var req = BuildRequest([]);

        // Act
        var response = await worker.Run(req, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Run_BlobNotFound_ReturnsNotFound()
    {
        // Arrange
        var (worker, _) = BuildWorker(new FakeDbConnection(), blobContent: null);
        var req = BuildRequest([new(BulkImportJob.BlobPathQueryParameter, NewImportBlobPath())]);

        // Act
        var response = await worker.Run(req, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Run_NewIrsRecords_PublishesAndReturnsOk()
    {
        // Arrange
        IReadOnlyList<IReadOnlyList<string>> newRows =
        [
            [NewChurchName(), NewStateCodeText(), NonLiturgicalNteeCode],
            [NewChurchName(), NewStateCodeText(), NonLiturgicalNteeCode],
        ];
        var csv = IrsCsv([IrsCsvColumns.Name, IrsCsvColumns.State, IrsCsvColumns.NteeCode], newRows);
        var connection = new FakeDbConnection();
        connection.Enqueue(FakeDbCommand.WithReader(ExistingKeysTable()));

        var (worker, sender) = BuildWorker(connection, blobContent: csv);
        var req = BuildRequest([new(BulkImportJob.BlobPathQueryParameter, NewImportBlobPath()), new(BulkImportJob.SourceQueryParameter, ChurchImportSources.Irs)]);

        // Act
        var response = await worker.Run(req, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        sender.Verify(
            s => s.SendMessagesAsync(It.Is<IEnumerable<ServiceBusMessage>>(m => m.Count() == newRows.Count), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Run_DuplicateRecord_SkipsExistingInDb()
    {
        // Arrange
        var firstExistingName = NewChurchName();
        var firstExistingState = NewStateCodeText();
        var secondExistingName = NewChurchName();
        var secondExistingState = NewStateCodeText();
        IReadOnlyList<IReadOnlyList<string>> existingRows =
        [
            [firstExistingName, firstExistingState, NonLiturgicalNteeCode],
            [secondExistingName, secondExistingState, NonLiturgicalNteeCode],
        ];
        var csv = IrsCsv([IrsCsvColumns.Name, IrsCsvColumns.State, IrsCsvColumns.NteeCode], existingRows);
        var connection = new FakeDbConnection();
        connection.Enqueue(FakeDbCommand.WithReader(ExistingKeysTable(
            (firstExistingName, firstExistingState),
            (secondExistingName, secondExistingState))));

        var (worker, sender) = BuildWorker(connection, blobContent: csv);
        var req = BuildRequest([new(BulkImportJob.BlobPathQueryParameter, NewImportBlobPath()), new(BulkImportJob.SourceQueryParameter, ChurchImportSources.Irs)]);

        // Act
        var response = await worker.Run(req, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        sender.Verify(
            s => s.SendMessagesAsync(It.IsAny<IEnumerable<ServiceBusMessage>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Run_OsmSource_ParsesOsmAndPublishes()
    {
        // Arrange
        var tags = AddressTags(NewChurchName(), NewCity(), NewStateCodeText(), NewZip());
        var connection = new FakeDbConnection();
        connection.Enqueue(FakeDbCommand.WithReader(ExistingKeysTable()));

        var (worker, sender) = BuildWorker(connection, blobContent: OsmDocument(OsmElement(tags)));
        var req = BuildRequest([new(BulkImportJob.BlobPathQueryParameter, NewImportBlobPath()), new(BulkImportJob.SourceQueryParameter, ChurchImportSources.Osm)]);

        // Act
        var response = await worker.Run(req, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        sender.Verify(
            s => s.SendMessagesAsync(It.Is<IEnumerable<ServiceBusMessage>>(m => m.Count() == ElementCountConstants.Single), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Run_DuplicateWithinSameFile_PublishesOnlyOnce()
    {
        // Arrange
        var repeatedName = NewChurchName();
        var repeatedState = NewStateCodeText();
        IReadOnlyList<IReadOnlyList<string>> duplicatedRows =
        [
            [repeatedName, repeatedState, NonLiturgicalNteeCode],
            [repeatedName, repeatedState, NteeCodes.Protestant],
        ];
        var csv = IrsCsv([IrsCsvColumns.Name, IrsCsvColumns.State, IrsCsvColumns.NteeCode], duplicatedRows);
        var connection = new FakeDbConnection();
        connection.Enqueue(FakeDbCommand.WithReader(ExistingKeysTable()));

        var (worker, sender) = BuildWorker(connection, blobContent: csv);
        var req = BuildRequest([new(BulkImportJob.BlobPathQueryParameter, NewImportBlobPath()), new(BulkImportJob.SourceQueryParameter, ChurchImportSources.Irs)]);

        // Act
        var response = await worker.Run(req, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        sender.Verify(
            s => s.SendMessagesAsync(It.Is<IEnumerable<ServiceBusMessage>>(m => m.Count() == ElementCountConstants.Single), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    private static string Decimal(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    private static string IrsCsv(IReadOnlyList<string> columns, IReadOnlyList<IReadOnlyList<string>> rows)
    {
        var lines = new List<string> { string.Join(',', columns) };
        foreach (var row in rows)
        {
            lines.Add(string.Join(',', row));
        }

        return string.Join('\n', lines);
    }

    private static Dictionary<string, string> AddressTags(string name, string city, string state, string zip) =>
        new(StringComparer.Ordinal)
        {
            [OsmTags.Name] = name,
            [OsmTags.City] = city,
            [OsmTags.State] = state,
            [OsmTags.Postcode] = zip,
        };

    private static Dictionary<string, object> OsmElement(Dictionary<string, string> tags) =>
        new(StringComparer.Ordinal) { [OsmTags.Tags] = tags };

    private static string OsmDocument(params Dictionary<string, object>[] elements) =>
        JsonSerializer.Serialize(new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [OsmTags.Elements] = elements,
        });

    private static DataTable ExistingKeysTable(params (string Name, string State)[] rows)
    {
        var table = new DataTable();
        table.Columns.Add(nameof(GeocodingRequest.CanonicalName), typeof(string));
        table.Columns.Add(nameof(GeocodingRequest.State), typeof(string));
        foreach (var (name, state) in rows)
        {
            table.Rows.Add(name, state);
        }

        return table;
    }

    private static (BulkImportJob Worker, Mock<ServiceBusSender> Sender) BuildWorker(
        FakeDbConnection connection,
        string? blobContent)
    {
        var azureResponse = Mock.Of<Response>(MockBehavior.Strict);

        var blobClient = new Mock<BlobClient>(MockBehavior.Strict);
        blobClient
            .Setup(b => b.ExistsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(Response.FromValue(blobContent is not null, azureResponse));
        if (blobContent is not null)
        {
            blobClient
                .Setup(b => b.DownloadContentAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(Response.FromValue(
                    BlobsModelFactory.BlobDownloadResult(content: BinaryData.FromString(blobContent)),
                    azureResponse));
        }

        var containerClient = new Mock<BlobContainerClient>(MockBehavior.Strict);
        containerClient.Setup(c => c.GetBlobClient(It.IsAny<string>())).Returns(blobClient.Object);

        var blobServiceClient = new Mock<BlobServiceClient>(MockBehavior.Strict);
        blobServiceClient.Setup(s => s.GetBlobContainerClient(BlobContainerNames.Imports)).Returns(containerClient.Object);

        var blobFactory = new Mock<IAzureClientFactory<BlobServiceClient>>(MockBehavior.Strict);
        blobFactory.Setup(f => f.CreateClient(AzureClientNames.Crgolden)).Returns(blobServiceClient.Object);

        var sender = new Mock<ServiceBusSender>(MockBehavior.Strict);
        sender.Setup(s => s.SendMessagesAsync(It.IsAny<IEnumerable<ServiceBusMessage>>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

        var serviceBusClient = new Mock<ServiceBusClient>(MockBehavior.Strict);
        serviceBusClient.Setup(c => c.CreateSender(ChurchQueueNames.GeocodingRequests)).Returns(sender.Object);

        var busFactory = new Mock<IAzureClientFactory<ServiceBusClient>>(MockBehavior.Strict);
        busFactory.Setup(f => f.CreateClient(AzureClientNames.Crgolden)).Returns(serviceBusClient.Object);

        var worker = new BulkImportJob(blobFactory.Object, new ChurchQueueSenders(busFactory.Object), connection, TelemetryHarness.Shared.Telemetry);
        return (worker, sender);
    }

    private static FakeHttpRequestData BuildRequest(IEnumerable<KeyValuePair<string, string>> query)
    {
        var queryCollection = new NameValueCollection();
        foreach (var (key, value) in query)
        {
            queryCollection[key] = value;
        }

        return new FakeHttpRequestData(queryCollection);
    }
}
