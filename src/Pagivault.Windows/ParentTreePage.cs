namespace Pagivault.Windows
{
    internal sealed class ParentTreeAssociation
    {
        public ParentTreeAssociation() { }
        public int Mcid { get; set; }
        public string[] ClaimedOwners { get; set; }
        public string MappedOwner { get; set; }
        public string Status { get; set; }
    }

    internal sealed class ParentTreePage
    {
        public ParentTreePage() { }
        public int Page { get; set; }
        public string PageObject { get; set; }
        public int? ParentKey { get; set; }
        public string KeyStatus { get; set; }
        public ParentTreeAssociation[] Associations { get; set; }
    }
}
