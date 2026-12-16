using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace Pagivault.Windows
{
    internal sealed class ProfileFinding
    {
        public ProfileFinding() { }
        public Finding Finding { get; set; }
        public string Severity { get; set; }
        public string ExclusionReason { get; set; }
    }

    internal sealed class ProfileReview
    {
        public ProfileReview() { }
        public int SchemaVersion { get; set; }
        public int ProfileSchemaVersion { get; set; }
        public string ProfileName { get; set; }
        public string ProfileVersion { get; set; }
        public string ProfileSha256 { get; set; }
        public string RuleSetVersion { get; set; }
        public string ValidatorVersion { get; set; }
        public string Scope { get; set; }
        public ProfileFinding[] Findings { get; set; }
        public ProfileFinding[] Excluded { get; set; }
        public int Errors { get; set; }
    }

    internal sealed class ReviewProfile
    {
        private const int Limit = 32768;
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        private readonly string name, version, hash;
        private readonly Dictionary<string, RulePolicy> policies;

        private sealed class RulePolicy
        {
            internal string Severity, ExclusionReason;
        }

        private ReviewProfile(string name, string version, string hash, Dictionary<string, RulePolicy> policies)
        {
            this.name = name;
            this.version = version;
            this.hash = hash;
            this.policies = policies;
        }

        internal static string ReadFile(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var reader = new BinaryReader(stream, Utf8))
            {
                if (stream.Length == 0 || stream.Length > Limit)
                    throw new InvalidDataException("A review profile must contain 1 to 32768 bytes of UTF-8 JSON.");
                int length = checked((int)stream.Length);
                byte[] bytes = reader.ReadBytes(length);
                if (bytes.Length != length) throw new EndOfStreamException("The review profile was incomplete.");
                return Utf8.GetString(bytes).TrimStart('\uFEFF');
            }
        }

        internal static ReviewProfile Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json) || Utf8.GetByteCount(json) > Limit)
                throw new InvalidDataException("Choose a UTF-8 review profile of up to 32768 bytes.");
            var parser = new JavaScriptSerializer { MaxJsonLength = Limit, RecursionLimit = 8 };
            var root = parser.DeserializeObject(json) as IDictionary<string, object>;
            if (root == null || root.Keys.Except(new[] { "schemaVersion", "name", "version", "rules" }).Any() ||
                !Equals(Value(root, "schemaVersion"), 1))
                throw new InvalidDataException("Review profile schemaVersion must be 1 and fields must match the documented schema.");
            string name = Value(root, "name") as string;
            if (!ValidText(name, 80))
                throw new InvalidDataException("A review profile needs a printable name of up to 80 characters.");
            string version = Value(root, "version") as string;
            if (root.ContainsKey("version") && !ValidText(version, 40))
                throw new InvalidDataException("A profile version must be printable text of up to 40 characters.");
            var rules = Value(root, "rules") as IList;
            if (rules == null || rules.Count > DocumentAnalysis.RuleIdentifiers.Length)
                throw new InvalidDataException("Review profile rules must be an array with at most one entry per supported rule.");
            var policies = new Dictionary<string, RulePolicy>(StringComparer.Ordinal);
            foreach (var item in rules)
            {
                var option = item as IDictionary<string, object>;
                if (option == null || option.Keys.Except(new[] { "rule", "severity", "exclude", "reason" }).Any())
                    throw new InvalidDataException("A policy entry must use the documented rule fields.");
                string rule = Value(option, "rule") as string;
                if (!DocumentAnalysis.RuleIdentifiers.Contains(rule) || policies.ContainsKey(rule))
                    throw new InvalidDataException("Each review policy must identify a supported rule once.");
                var policy = new RulePolicy();
                if (Equals(Value(option, "exclude"), true))
                {
                    policy.ExclusionReason = Value(option, "reason") as string;
                    if (option.ContainsKey("severity") || !ValidText(policy.ExclusionReason, 300))
                        throw new InvalidDataException("An exclusion needs a reason of up to 300 characters.");
                }
                else
                {
                    policy.Severity = Value(option, "severity") as string;
                    if (option.ContainsKey("exclude") || option.ContainsKey("reason") ||
                        (policy.Severity != "error" && policy.Severity != "warning" && policy.Severity != "info"))
                        throw new InvalidDataException("Choose severity error, warning or info, or supply an exclusion with a reason.");
                }
                policies.Add(rule, policy);
            }
            return new ReviewProfile(name, version, Cli.Fingerprint(Utf8.GetBytes(json)), policies);
        }

        internal ProfileReview Evaluate(ClassicPdf pdf)
        {
            var all = DocumentAnalysis.Validate(pdf).Select(finding =>
            {
                RulePolicy policy;
                policies.TryGetValue(finding.Rule, out policy);
                string severity = finding.Level == "Manual" ? "info" : policy == null ? "error" : policy.Severity ?? "error";
                return new ProfileFinding { Finding = finding, Severity = severity,
                    ExclusionReason = policy == null ? null : policy.ExclusionReason };
            }).ToArray();
            var active = all.Where(item => item.ExclusionReason == null).ToArray();
            return new ProfileReview { SchemaVersion = 1, ProfileSchemaVersion = 1, ProfileName = name, ProfileVersion = version, ProfileSha256 = hash,
                RuleSetVersion = DocumentAnalysis.RuleSetVersion, ValidatorVersion = typeof(ReviewProfile).Assembly.GetName().Version.ToString(),
                Scope = Reports.Scope, Findings = active, Excluded = all.Where(item => item.ExclusionReason != null).ToArray(),
                Errors = active.Count(item => item.Severity == "error") };
        }

        private static bool ValidText(string value, int maximum)
        {
            return !string.IsNullOrWhiteSpace(value) && value.Length <= maximum && !value.Any(char.IsControl);
        }

        private static object Value(IDictionary<string, object> fields, string key)
        {
            object value;
            return fields.TryGetValue(key, out value) ? value : null;
        }
    }
}
