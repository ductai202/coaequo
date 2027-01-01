using Coaequo.Modules.Review.Domain;

namespace Coaequo.UnitTests.Review;

public sealed class BundleApprovalScopeTests
{
    private static readonly Guid Tenant=Guid.Parse("60000000-0000-4000-8000-000000000001");
    private static readonly Guid Plan=Guid.Parse("60000000-0000-4000-8000-000000000002");
    private static readonly Guid Connection=Guid.Parse("60000000-0000-4000-8000-000000000003");
    private static readonly Guid Namespace=Guid.Parse("60000000-0000-4000-8000-000000000004");
    private static readonly Guid Creator=Guid.Parse("60000000-0000-4000-8000-000000000005");
    private static readonly Guid Requester=Guid.Parse("60000000-0000-4000-8000-000000000006");
    private static readonly Guid Reviewer=Guid.Parse("60000000-0000-4000-8000-000000000007");
    private static readonly Guid Member=Guid.Parse("60000000-0000-4000-8000-000000000008");
    private static readonly Guid Case=Guid.Parse("60000000-0000-4000-8000-000000000009");
    private static readonly DateTimeOffset Now=new(2026,12,31,9,0,0,TimeSpan.Zero);

    [Fact]
    public void Scope_selects_only_pending_create_or_update_and_retains_immutable_exclusions()
    {
        var policy=Policy(2);
        var pin=Pin(policy);
        var items=Items();
        var scope=BundleApprovalScope.Create(pin,policy,Counts(),items);

        Assert.Equal(pin,scope.Pin);
        Assert.Equal(Counts(),scope.Counts);
        Assert.Equal(2,scope.SelectedItems.Count);
        Assert.Equal(new[] { ItemId(1),ItemId(2) },scope.SelectedItems.Select(x=>x.Id).ToArray());
        Assert.Equal(new[] { ItemId(3),ItemId(4),ItemId(5),ItemId(6) },scope.ExcludedItems.Select(x=>x.Id).ToArray());
        Assert.Contains(scope.ExcludedItems,x=>x.ReasonCode=="login_email_change_held");
        Assert.Equal(1L,scope.Counts.Rejected); // parser-rejected source rows are not phantom item IDs
        Assert.False(scope.ExceedsRecordThreshold);
        Assert.Matches("^[0-9a-f]{64}$",scope.ScopeDigest);

        var shuffled=BundleApprovalScope.Create(pin,policy,Counts(),items.Reverse());
        Assert.Equal(scope.ScopeDigest,shuffled.ScopeDigest);
        items[0]=items[0] with { Id=Guid.NewGuid() };
        Assert.Equal(ItemId(1),scope.SelectedItems[0].Id);
        Assert.Equal(scope.ScopeDigest,shuffled.ScopeDigest);
    }

    [Fact]
    public void Changing_target_policy_content_selected_or_excluded_membership_changes_scope_digest()
    {
        var policy=Policy(2);
        var pin=Pin(policy);
        var digest=BundleApprovalScope.Create(pin,policy,Counts(),Items()).ScopeDigest;
        foreach(var changed in new[]
        {
            pin with { PlanId=Guid.NewGuid() },pin with { TargetConnectionId=Guid.NewGuid() },
            pin with { NamespaceId=Guid.NewGuid() },pin with { ManifestHash=Hash('e') },pin with { ContentHash=Hash('f') }
        })
            Assert.NotEqual(digest,BundleApprovalScope.Create(changed,policy,Counts(),Items()).ScopeDigest);

        var newPolicy=Policy(3,revision:2);
        Assert.NotEqual(digest,BundleApprovalScope.Create(Pin(newPolicy),newPolicy,Counts(),Items()).ScopeDigest);
        foreach (var change in new Func<BundleApprovalItem[],BundleApprovalItem[]>[]
        {
            x=>Replace(x,0,x[0] with { Id=Guid.NewGuid() }), x=>Replace(x,0,x[0] with { LogicalDigest=Hash('d') }),
            x=>Replace(x,0,x[0] with { SourceRow=20L }),x=>Replace(x,0,x[0] with { MemberId=Guid.NewGuid() }),
            x=>Replace(x,0,x[0] with { EntityKind="course" }),x=>Replace(x,1,x[1] with { ExpectedTargetVersion=8L }),
            x=>Replace(x,0,x[0] with { CaseId=Guid.NewGuid() }),x=>Replace(x,0,x[0] with { CaseVersion=7L }),
            x=>Replace(x,2,x[2] with { ReasonCode="deactivation_held" }),
            x=>Replace(x,2,x[2] with { Id=Guid.NewGuid() })
        })
            Assert.NotEqual(digest,BundleApprovalScope.Create(pin,policy,Counts(),change(Items())).ScopeDigest);
        Assert.NotEqual(digest,BundleApprovalScope.Create(pin,policy,Counts() with { Rejected=2 },Items()).ScopeDigest);
    }

    [Fact]
    public void Empty_or_inconsistent_or_duplicate_scope_is_rejected()
    {
        var policy=Policy(2);
        var pin=Pin(policy);
        Assert.Throws<BundleApprovalScopeException>(()=>BundleApprovalScope.Create(pin,policy,
            new(0,0,0,0,0,0,0),[]));
        Assert.Throws<BundleApprovalScopeException>(()=>BundleApprovalScope.Create(pin,policy,
            new(1,0,1,0,0,0,0),[Items()[2]]));
        Assert.Throws<BundleApprovalScopeException>(()=>BundleApprovalScope.Create(pin,policy,Counts() with { Eligible=1 },Items()));
        Assert.Throws<BundleApprovalScopeException>(()=>BundleApprovalScope.Create(pin,policy,Counts() with { Rejected=-1 },Items()));
        Assert.Throws<BundleApprovalScopeException>(()=>BundleApprovalScope.Create(pin,policy,Counts(),Replace(Items(),1,Items()[0])));
        Assert.Throws<BundleApprovalScopeException>(()=>BundleApprovalScope.Create(pin,policy,Counts(),Replace(Items(),1,
            Items()[1] with { SourceRow=Items()[0].SourceRow })));
        Assert.Throws<BundleApprovalScopeException>(()=>BundleApprovalScope.Create(pin with { ContentHash="bad" },policy,Counts(),Items()));
        Assert.Throws<BundleApprovalScopeException>(()=>BundleApprovalScope.Create(pin with { DigestContract="unknown" },policy,Counts(),Items()));
        Assert.Throws<BundleApprovalScopeException>(()=>BundleApprovalScope.Create(pin,policy with { ContentHash=Hash('a') },Counts(),Items()));
        Assert.Throws<BundleApprovalScopeException>(()=>BundleApprovalScope.Create(pin with { TenantId=Guid.NewGuid() },policy,Counts(),Items()));
    }

    [Fact]
    public void Unsupported_pending_operation_malformed_audit_membership_or_nonpending_intent_never_enters_scope()
    {
        var policy=Policy(2);
        var pin=Pin(policy);
        var items=Items();
        foreach(var changed in new[]
        {
            items[0] with { Operation="merge" },items[0] with { Operation="deactivate" },items[0] with { Operation="clear" },
            items[0] with { State="Candidate" },items[0] with { State="Unknown" },
            items[0] with { LogicalDigest=null },items[0] with { ReasonCode="login_email_change_held" },
            items[0] with { ExpectedTargetVersion=5L },items[0] with { MemberId=null },
            items[0] with { SourceRow=1L },items[0] with { EntityKind="progress" },items[0] with { CaseVersion=null }
        })
            Assert.Throws<BundleApprovalScopeException>(()=>BundleApprovalScope.Create(pin,policy,Counts(),Replace(items,0,changed)));
        Assert.Throws<BundleApprovalScopeException>(()=>BundleApprovalScope.Create(pin,policy,Counts(),
            Replace(items,2,items[2] with { Operation="update" })));
        Assert.Throws<BundleApprovalScopeException>(()=>BundleApprovalScope.Create(pin,policy,Counts(),
            Replace(items,3,items[3] with { ReasonCode=null })));
    }

    [Theory]
    [InlineData("login_email_change_held")]
    [InlineData("deactivation_held")]
    [InlineData("unsupported_high_risk_action")]
    [InlineData("learner_name_conflict")]
    [InlineData("similarity_requires_review")]
    public void Held_risk_evidence_remains_excluded_and_committed_to_exact_scope(string reason)
    {
        var policy=Policy(2);var pin=Pin(policy);
        var item=Items()[2] with{ReasonCode=reason,CaseId=Case,CaseVersion=2};
        var scope=BundleApprovalScope.Create(pin,policy,Counts(),Replace(Items(),2,item));
        Assert.Equal(new[]{ItemId(1),ItemId(2)},scope.SelectedItems.Select(x=>x.Id));
        var excluded=Assert.Single(scope.ExcludedItems,x=>x.Id==item.Id);
        Assert.Equal(item,excluded);Assert.Equal("none",excluded.Operation);Assert.Null(excluded.LogicalDigest);
        Assert.NotEqual(scope.ScopeDigest,BundleApprovalScope.Create(pin,policy,Counts(),Replace(Items(),2,item with{CaseVersion=3})).ScopeDigest);
        Assert.Throws<BundleApprovalScopeException>(()=>BundleApprovalScope.Create(pin,policy,Counts(),Replace(Items(),2,item with{CaseVersion=null})));
    }

    [Fact]
    public void Unrecognized_policy_contract_is_not_an_override_for_approval_scope()
    {
        var policy=Policy(2);var pin=Pin(policy);
        var unsupported=policy with{PolicyContract="synthetic-exception-v1"};
        var denied=Assert.Throws<BundleApprovalScopeException>(()=>BundleApprovalScope.Create(pin,unsupported,Counts(),Items()));
        Assert.Equal("approval_policy_pin_invalid",denied.Code);
    }
    [Theory]
    [InlineData(1,true)]
    [InlineData(2,false)]
    [InlineData(3,false)]
    public void Record_threshold_is_strictly_above_configured_policy_not_equal(int threshold,bool highRisk)
    {
        var policy=Policy(threshold);
        var scope=BundleApprovalScope.Create(Pin(policy),policy,Counts(),Items());
        Assert.Equal(threshold,scope.RecordThreshold);
        Assert.Equal(highRisk,scope.ExceedsRecordThreshold);
        Assert.Equal(2L,scope.Counts.Eligible);
    }

    [Fact]
    public void Independent_normal_decision_accepts_approve_and_reject_business_rules_only()
    {
        Assert.True(BundleApprovalDecisionRules.IsIndependent(Creator,Requester,Reviewer));
        Assert.True(BundleApprovalDecisionRules.IsIndependent(Creator,Creator,Reviewer));
        Assert.False(BundleApprovalDecisionRules.IsIndependent(Creator,Requester,Creator));
        Assert.False(BundleApprovalDecisionRules.IsIndependent(Creator,Requester,Requester));

        foreach(var (decision,state) in new[] { ("approve","Approved"),("reject","Rejected") })
        {
            var result=BundleApprovalDecisionRules.Check(Creator,Requester,Reviewer,"AwaitingApproval","Pending",
                decision,"Reviewed exact eligible scope",Now.AddHours(1),Now);
            Assert.True(result.IsValid);
            Assert.Equal(state,result.ResultingApprovalState);
        }
        foreach(var reviewer in new[] { Creator,Requester,Guid.Empty })
            Assert.False(BundleApprovalDecisionRules.Check(Creator,Requester,reviewer,"AwaitingApproval","Pending",
                "approve","reason",Now.AddHours(1),Now).IsValid);
        Assert.False(BundleApprovalDecisionRules.Check(Creator,Requester,Reviewer,"AwaitingApproval","Rejected",
            "approve","reason",Now.AddHours(1),Now).IsValid);
        Assert.False(BundleApprovalDecisionRules.Check(Creator,Requester,Reviewer,"AwaitingApproval","Pending",
            "renew","reason",Now.AddHours(1),Now).IsValid);
        Assert.False(BundleApprovalDecisionRules.Check(Creator,Requester,Reviewer,"AwaitingApproval","Pending",
            "approve"," ",Now.AddHours(1),Now).IsValid);
        Assert.False(BundleApprovalDecisionRules.Check(Creator,Requester,Reviewer,"AwaitingApproval","Pending",
            "approve","reason",Now,Now).IsValid);
    }

    private static BundleApprovalCounts Counts()=>new(6,2,1,1,1,1,1);
    private static BundleApprovalItem[] Items()=>
    [
        new(ItemId(1),"Pending","create",Hash('a'),null,Member,2,"learner",null,Case,1),
        new(ItemId(2),"Pending","update",Hash('b'),null,Member,3,"learner",7),
        new(ItemId(3),"Held","none",null,"login_email_change_held",Member,4,"learner"),
        new(ItemId(4),"Blocked","none",null,"parent_unproven",Member,5,"enrollment"),
        new(ItemId(5),"Unchanged","unchanged",Hash('c'),null,Member,6,"learner",3),
        new(ItemId(6),"Duplicate","none",null,"duplicate_exact",Member,7,"learner")
    ];

    private static Guid ItemId(int value)=>Guid.Parse($"70000000-0000-4000-8000-{value:D12}");
    private static string Hash(char value)=>new(value,64);
    private static BundleApprovalItem[] Replace(BundleApprovalItem[] items,int index,BundleApprovalItem replacement)
    {
        var copy=items.ToArray();copy[index]=replacement;return copy;
    }
    private static BusinessPolicyRevision Policy(int threshold,long revision=1)
    {
        var id=revision==1?Guid.Parse("60000000-0000-4000-8000-000000000010"):
            Guid.Parse("60000000-0000-4000-8000-000000000011");
        return new(Tenant,id,revision,BusinessPolicyRevision.SyntheticContract,threshold,
            BusinessPolicyRevision.ComputeDigest(Tenant,revision,threshold),Creator,"synthetic reviewed rules",Now.UtcDateTime);
    }
    private static BundleApprovalPlanPin Pin(BusinessPolicyRevision policy)=>new(Tenant,Plan,Connection,Namespace,
        Hash('1'),Hash('2'),"coaequo-bundle-logical-v1",policy.Pin);
}
