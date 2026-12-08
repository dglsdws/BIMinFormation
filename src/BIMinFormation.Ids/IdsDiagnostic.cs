namespace BIMinFormation.Ids
{
    public enum DiagnosticSeverity
    {
        /// <summary>The file does not follow IDS 1.0; a validator would not accept it, or the rule never passes.</summary>
        Error,

        /// <summary>The file is accepted, but something should be reviewed by the author or the user.</summary>
        Warning,
    }

    /// <summary>Stable codes, used in tests and in the report.</summary>
    public static class DiagnosticCodes
    {
        public const string XmlInvalid = "IDS001";
        public const string NotIds = "IDS002";
        public const string MissingElement = "IDS003";
        public const string InvalidIfcVersion = "IDS004";
        public const string InvalidOccurs = "IDS005";
        public const string ProhibitedWithRequirements = "IDS006";
        public const string InvalidCardinality = "IDS007";
        public const string EntityNotUppercase = "IDS008";
        public const string ImpossibleEntityRequirement = "IDS009";
        public const string InvalidDataType = "IDS010";
        public const string ValueNotValidForDataType = "IDS011";
        public const string PatternOnNonString = "IDS012";
        public const string InvalidRegex = "IDS013";
        public const string InvalidRelation = "IDS014";
        public const string UnknownElement = "IDS015";
        public const string UnknownEntity = "IDS016";
        public const string InvalidAttribute = "IDS017";
        public const string AttributeValueNotComparable = "IDS018";
        public const string PredefinedTypeNotSupported = "IDS019";

        // aligned with the buildingSMART IDS Audit Tool (tools/oracle/audit_compare.py): errors there, errors here
        /// <summary>Attribute or property with an empty name: no model meets it (official error 103).</summary>
        public const string EmptyFacetName = "IDS020";
        /// <summary>A <c>Pset_</c> set that is not a standard one: the prefix is reserved (official error 401).</summary>
        public const string ReservedStandardPrefix = "IDS021";
        /// <summary>A standard property with a data type other than the standard one (official error 103).</summary>
        public const string StandardDataTypeInvalid = "IDS022";
        /// <summary>A value outside the list of an enumerated standard property (official error 103).</summary>
        public const string ValueNotInStandardList = "IDS023";
        /// <summary>A restriction base that does not fit the data type, e.g. xs:string for IFCURIREFERENCE (official error 303).</summary>
        public const string RestrictionBaseMismatch = "IDS024";
        /// <summary>The file does not declare IDS 1.0 (e.g. 0.9.x): the official tool does not audit it.</summary>
        public const string VersionNotRecognized = "IDS025";

        // IDSW01 (empty name) and IDSW11 (standard data type) became the errors IDS020 and IDS022: not reused
        public const string UnusualOccurs = "IDSW02";
        public const string UnknownDataType = "IDSW03";
        public const string MissingDataType = "IDSW04";
        public const string EmptyApplicability = "IDSW05";
        public const string DuplicateSpecification = "IDSW06";
        public const string NoSpecifications = "IDSW07";
        public const string EntityNotInAllVersions = "IDSW08";
        public const string PropertyNotInStandardSet = "IDSW09";
        public const string UnknownStandardSet = "IDSW10";
        public const string StandardValueNotValid = "IDSW12";
        /// <summary>xs:totalDigits / xs:fractionDigits: outside the IDS 1.0 restrictions and not checked (as in IfcTester).</summary>
        public const string RestrictionNotChecked = "IDSW13";
        /// <summary>^ or $ in xs:pattern: literal characters in XSD (and in IfcTester), not anchors.</summary>
        public const string PatternAnchor = "IDSW14";
    }

    public sealed class IdsDiagnostic
    {
        public DiagnosticSeverity Severity { get; }

        public string Code { get; }

        public string Message { get; }

        public string? FilePath { get; }

        public int Line { get; }

        public string? SpecificationName { get; }

        public IdsDiagnostic(DiagnosticSeverity severity, string code, string message, string? filePath, int line,
            string? specificationName)
        {
            Severity = severity;
            Code = code;
            Message = message;
            FilePath = filePath;
            Line = line;
            SpecificationName = specificationName;
        }

        public override string ToString()
        {
            string where = FilePath == null ? "" : System.IO.Path.GetFileName(FilePath) + (Line > 0 ? ":" + Line : "") + " ";
            string spec = SpecificationName == null ? "" : "[" + SpecificationName + "] ";
            return where + Code + " " + spec + Message;
        }
    }
}
