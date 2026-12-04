"""Check the native unit test reports or the CodeQL SARIF results before deployment."""

import argparse
import json
from pathlib import Path
import xml.etree.ElementTree as ET


def check_unit(directory):
    for tfm in ("net8.0", "net10.0"):
        report, = directory.glob(f"*_{tfm}_*.trx")
        root = ET.parse(report)
        counters = root.find(".//{*}Counters")
        total = int(counters.get("total"))
        if total == 0 or int(counters.get("passed")) != total:
            raise ValueError(f"{report.name}: some tests failed or were skipped")
        azure = {test.get("id") for test in root.findall(".//{*}UnitTest")
                 if test.find(".//{*}TestCategoryItem[@TestCategory='AzureBlob']") is not None}
        passed = {test.get("testId") for test in root.findall(".//{*}UnitTestResult[@outcome='Passed']")}
        if not azure or not azure.issubset(passed):
            raise ValueError(f"{report.name}: expected all Azure Blob integration tests to pass")
        print(f"{tfm}: {total} tests passed, including {len(azure)} Azure Blob tests.")


def check_sast(directory):
    reports = list(directory.rglob("*.sarif"))
    if not reports:
        raise ValueError("CodeQL did not produce a SARIF report")
    for report in reports:
        runs = json.loads(report.read_text())["runs"]
        if not runs:
            raise ValueError(f"{report.name}: CodeQL did not record an analysis run")
        for run in runs:
            if any(not invocation.get("executionSuccessful", True) for invocation in run.get("invocations", [])):
                raise ValueError(f"{report.name}: CodeQL reported an unsuccessful invocation")
            tool = run["tool"]
            rules = {rule["id"]: rule for extension in [tool["driver"], *tool.get("extensions", [])]
                     for rule in extension.get("rules", [])}
            for result in run.get("results", []):
                rule = rules.get(result["ruleId"], {})
                severity = float(rule.get("properties", {}).get("security-severity", 0))
                level = result.get("level", rule.get("defaultConfiguration", {}).get("level", "warning"))
                if severity >= 7 or level == "error":
                    raise ValueError(f"{report.name}: CodeQL {result['ruleId']} requires attention")
        print(f"{report.name}: CodeQL passed the security gate.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("check", choices=("unit", "sast"))
    parser.add_argument("directory", type=Path)
    args = parser.parse_args()
    (check_unit if args.check == "unit" else check_sast)(args.directory)
