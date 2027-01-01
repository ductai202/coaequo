using System.Text.Json;
using Coaequo.Modules.Review.Domain;

namespace Coaequo.UnitTests.Review;

public sealed class ConflictDispositionTests
{
    private readonly Guid source=Guid.NewGuid();
    private ConflictRecord Row(string kind,string system,string identity,string hash,params (string Key,string Text)[] fields)
    {
        var payload=JsonSerializer.Serialize(fields.ToDictionary(f=>f.Key,f=>new{kind=4,text=f.Text}));
        return new(kind,system,source,Guid.NewGuid(),2,new string(hash[0],64),new string('a',64),1,1,identity,payload);
    }
    [Fact]
    public void Same_learner_key_conflicting_name_is_high_risk_not_keep_separate()
    {
        var one=Row("learner","LegacyTms","000001","a",("legal_name","Synthetic One"));
        var two=Row("learner","LegacyLms","000001","b",("legal_name","Synthetic Two")) with {SourceConnectionId=Guid.NewGuid()};
        var result=Assert.IsType<ConflictClassification>(ConflictRules.Classify([one,two]));
        Assert.Equal("learner_name_conflict",result.Reason);
        Assert.Equal("High",result.Risk); Assert.False(result.CanKeepSeparate);
    }
    [Fact]
    public void Shared_mailbox_never_creates_a_merge_and_only_distinct_keys_can_keep_separate()
    {
        var one=Row("learner","LegacyTms","000001","a",("usr_mail","shared@example.invalid"));
        var two=Row("learner","LegacyLms","000002","b",("usr_mail","shared@example.invalid")) with {SourceConnectionId=Guid.NewGuid()};
        var result=Assert.IsType<ConflictClassification>(ConflictRules.Classify([one,two]));
        Assert.Equal("similarity_requires_review",result.Reason);
        Assert.True(result.CanKeepSeparate);
        Assert.Null(ConflictRules.Classify([one,two with {NaturalIdentity=one.NaturalIdentity}]));
    }
    [Theory]
    [InlineData(" \tSHARED@example.invalid\u00a0","shared@example.invalid","usr_mail",true)]
    [InlineData("Nguyễn An","nguyễn an","legal_name",true)]
    [InlineData("Nguyễn An","NGUYỄN AN","legal_name",false)]
    public void Candidate_uses_conservative_stable_shared_signal(string a,string b,string field,bool expected)
    {
        var one=Row("learner","LegacyTms","000001","a",(field,a));
        var two=Row("learner","LegacyLms","000002","b",(field,b)) with {SourceConnectionId=Guid.NewGuid()};
        var result=Assert.IsType<ConflictClassification>(ConflictRules.Classify([one,two]));
        Assert.Equal("similarity_requires_review",result.Reason);
        Assert.True(result.CanKeepSeparate);
        Assert.Equal(expected,result.CandidateSharedSignal);
    }
    [Fact]
    public void Exact_duplicates_are_not_conflict_but_divergent_same_key_is_held()
    {
        var one=Row("course","LegacyTms",new string('A',64),"a",("title","Synthetic Course"));
        var same=one with {RowNumber=3};
        Assert.Null(ConflictRules.Classify([one,same]));
        var different=same with {RecordHash=new string('b',64)};
        var result=Assert.IsType<ConflictClassification>(ConflictRules.Classify([one,different]));
        Assert.Equal("duplicate_content_conflict",result.Reason); Assert.False(result.CanKeepSeparate);
    }
    [Theory]
    [InlineData("course","title","authority_versions_incomparable_or_not_newer")]
    [InlineData("enrollment","enrollment_status","mandatory_progress_disagrees_or_unproven")]
    public void Cross_system_disagreement_is_held(string kind,string field,string expected)
    {
        var one=Row(kind,"LegacyTms",new string('A',64),"a",(field,"Synthetic one"));
        var two=Row(kind,"LegacyLms",new string('A',64),"b",(field,"Synthetic two")) with {SourceConnectionId=Guid.NewGuid()};
        var result=Assert.IsType<ConflictClassification>(ConflictRules.Classify([one,two]));
        Assert.Equal(expected,result.Reason); Assert.False(result.CanKeepSeparate);
        Assert.Null(ConflictRules.Classify([one,two with {EntityKind=kind=="course"?"enrollment":"course"}]));
    }
    [Fact]
    public void Evidence_digest_is_order_independent_but_commits_exact_record_scope()
    {
        var one=Row("learner","LegacyTms","000001","a",("usr_mail","shared@example.invalid"));
        var two=Row("learner","LegacyLms","000002","b",("usr_mail","shared@example.invalid"));
        var digest=ConflictRules.EvidenceDigest([one,two]);
        Assert.Equal(digest,ConflictRules.EvidenceDigest([two,one]));
        Assert.NotEqual(digest,ConflictRules.EvidenceDigest([one,two with {SourceVersion=2}]));
        Assert.NotEqual(digest,ConflictRules.EvidenceDigest([one,two with {SnapshotId=Guid.NewGuid()}]));
    }
}
