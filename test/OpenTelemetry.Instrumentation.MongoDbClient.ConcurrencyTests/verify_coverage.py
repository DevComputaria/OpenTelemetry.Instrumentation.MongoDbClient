import sys
import xml.etree.ElementTree as ET


def main(path):
    root = ET.parse(path).getroot()
    module = next(
        (item for item in root.findall(".//Module")
         if item.findtext("ModuleName") == "OpenTelemetry.Instrumentation.MongoDbClient"),
        None,
    )
    if module is None:
        raise ValueError("Instrumentation assembly is missing from the coverage report")

    classes = {
        item.findtext("FullName"): item.find("Summary")
        for item in module.findall("./Classes/Class")
    }
    for name in (
        "OpenTelemetry.Instrumentation.MongoDbClient.MongoDbClientInstrumentation",
        "OpenTelemetry.Instrumentation.MongoDbClient.Implementation.MongoDbClientDiagnosticListener",
    ):
        summary = classes.get(name)
        if summary is None or int(summary.get("visitedSequencePoints", "0")) == 0:
            raise ValueError(f"No coverage visits recorded for {name}")

    summary = module.find("Summary")
    if summary is None or int(summary.get("numBranchPoints", "0")) == 0:
        raise ValueError("Instrumentation branch coverage is missing")

    print("### Coyote coverage (AltCover)")
    print()
    print(f"- Sequence points: {summary.get('sequenceCoverage')}%")
    print(f"- Branches: {summary.get('branchCoverage')}%")
    print()
    print("Coverage is reported separately from the standard test suite and does not measure schedule coverage.")


if __name__ == "__main__":
    main(sys.argv[1])
