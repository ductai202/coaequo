using System.Security.Cryptography;
using System.Text;
using Coaequo.IntegrationTests.Sources;
using Coaequo.Modules.Access.Contracts;
using Coaequo.Modules.Execution.Contracts;
using Coaequo.Modules.Infrastructure.Persistence;
using Coaequo.Modules.Mapping.Application;
using Coaequo.Modules.Mapping.Contracts;
using Coaequo.Modules.Review.Application;
using Coaequo.Modules.Review.Contracts;
using Coaequo.Modules.Sources.Application;
using Coaequo.Modules.Sources.Contracts;
using Coaequo.Modules.Sources.Infrastructure;
using Dapper;
using Npgsql;

namespace Coaequo.IntegrationTests.Execution;

/// <summary>Database guard regression, independent of bundle service semantics. Every row is disposable synthetic.</summary>
public sealed class BundleRawGuardTests(SourcesIntegrationFixture fixture):IClassFixture<SourcesIntegrationFixture>
{
    [Fact]
    public async Task Raw_identity_case_and_late_detail_are_closed_and_source_seal_respects_validation_advisory()
    {
        var ct=TestContext.Current.CancellationToken;
        var tenant=fixture.TenantA; var actor=fixture.ActorA;
        await using var owner=new NpgsqlConnection(fixture.Owner);await owner.OpenAsync(ct);
        var steward=Guid.NewGuid();
        await owner.ExecuteAsync("""
            INSERT INTO access.account(id,issuer,subject,display_name) VALUES(@steward,'raw-guard',@steward::text,'Synthetic steward');
            INSERT INTO access.membership(tenant_id,actor_id,display_name,roles) VALUES(@tenant,@steward,'Synthetic steward',ARRAY['Steward']);
            """,new{tenant,steward});
        var policy=(await new BusinessPolicyService(fixture.Store).ActivateSyntheticAsync(
            new CurrentScope(steward,tenant,"Synthetic steward","A",["Steward"],false,"test"),0,100,"Guard fixture",ct)).Pin;
        var tms=await ImportAsync("Guard TMS","LegacyTms","learner",
            "tms_id,emp_no,legal_name,st_cd,source_version\nL1,000001,Synthetic A,1,3\nL2,000001,Synthetic B,1,3\nL3,??,Synthetic C,1,3\n");
        var lms=await ImportAsync("Guard LMS","LegacyLms","learner",
            "lms_id,emp_no,legal_name,st_cd,source_version\nX1,000001,Synthetic A,1,3\n");
        var rows=await fixture.Reader.ReadPageAsync(new(tenant,tms.Id),10,ct);
        Assert.Equal(3,rows.Count);
        Assert.Null(rows[2].NaturalIdentity);
        var service=new TypedMappingService(fixture.Store,fixture.Reader);
        var mapping=await service.CreateAsync(fixture.EngineerA,new(tms.Id,"Guard learner mapping",policy),ct);
        foreach(var field in new[]{"employeeNumber","legalName","status"})
            mapping=await service.DecideAsync(fixture.EngineerA,mapping.Id,new(field,"Accept",mapping.Revision,"Synthetic review"),ct);
        mapping=await service.PublishAsync(fixture.EngineerA,mapping.Id,new(mapping.Revision,policy,"Synthetic publish"),ct);
        var target=await fixture.Service.CreateConnectionAsync(fixture.EngineerA,new("Guard target","LearnerSimulator","primary"),ct);
        var ns=Guid.NewGuid();
        var conflicts=new ConflictCaseService(fixture.Store,new GuardOutcome(ns));
        var caseId=await conflicts.OpenFromSealedRowsAsync(fixture.EngineerA,target.Id,
            [new(tms.Id,rows[0].RowNumber),new(tms.Id,rows[1].RowNumber)],ct);
        Assert.NotNull(caseId);

        var errors=new List<string>(); // Exercise every independent guard even against a known failing baseline.
        var plan=await CreatePlanAsync();
        await BeginValidationAsync(plan.Id);

        var first=rows[0];
        await ExpectRejectedAsync(ItemInsert,ItemArgs(plan,Guid.NewGuid(),first,"FORGED",null,null),
            PostgresErrorCodes.CheckViolation,"bundle_item_identity_invalid","forged canonical identity");
        await ExpectRejectedAsync(ItemInsert,ItemArgs(plan,Guid.NewGuid(),first,first.NaturalIdentity,caseId,null),
            PostgresErrorCodes.CheckViolation,null,"half-null case version");
        await ExpectRejectedAsync(ItemInsert,ItemArgs(plan,Guid.NewGuid(),first,first.NaturalIdentity,null,1),
            PostgresErrorCodes.CheckViolation,null,"half-null case ID");

        var (itemId,manifestDigest)=await InsertHeldItemsAndManifestAsync(plan);
        await using(var seal=await fixture.Store.OpenAsync(tenant,ct))
        await using(var late=await fixture.Store.OpenAsync(tenant,ct))
        {
            await FinalizeAsync(seal,plan.Id,manifestDigest);
            var append=late.Connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO execution.bundle_item_evidence(tenant_id,plan_id,item_id,item_entity,member_id,snapshot_id,entity,row_number,record_hash,purpose)
                VALUES(@tenant,@plan,@itemId,'learner',@member,@snapshot,'learner',@row,@hash,'source_comparison')
                """,new{tenant,plan=plan.Id,itemId,member=plan.TmsMember,snapshot=tms.Id,row=first.RowNumber,hash=first.Hash},
                late.Transaction,cancellationToken:ct));
            var sealCommitted=false;
            try
            {
                // Genuine lock observation, not a sleep-based assumption: append must block behind the header UPDATE.
                var waiting=await WaitForBlockOrCompletionAsync(late.Connection.ProcessID,seal.Connection.ProcessID,append);
                if(!waiting)
                {
                    await append.WaitAsync(TimeSpan.FromSeconds(7),ct);
                    errors.Add("late detail insert passed while header finalization held");
                    await late.Transaction.RollbackAsync(ct);
                    await seal.CommitAsync(ct);sealCommitted=true;
                }
                else
                {
                    await seal.CommitAsync(ct);sealCommitted=true;
                    var ex=await Assert.ThrowsAsync<PostgresException>(async()=>await append.WaitAsync(TimeSpan.FromSeconds(7),ct));
                    Assert.Equal(PostgresErrorCodes.CheckViolation,ex.SqlState);
                    Assert.Equal("bundle_detail_requires_validation",ex.MessageText);
                }
            }
            finally
            {
                if(!sealCommitted) await seal.Transaction.RollbackAsync(CancellationToken.None);
                try{await append.WaitAsync(TimeSpan.FromSeconds(7),ct);}catch(Exception) when(append.IsCompleted){ }
            }
        }
        Assert.Equal("Validated",await owner.ExecuteScalarAsync<string>("SELECT state FROM execution.migration_plan WHERE tenant_id=@tenant AND id=@id",new {tenant,id=plan.Id}));
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.bundle_item_evidence WHERE tenant_id=@tenant AND plan_id=@id",new {tenant,id=plan.Id}));

        // Item INSERT itself must read the newly committed header state after an empty validation is reset.
        // No duplicate/row-count guard can protect the reset race if it sees no uncommitted items.
        var resetRace=await CreatePlanAsync();
        await BeginValidationAsync(resetRace.Id);
        await using(var reset=await fixture.Store.OpenAsync(tenant,ct))
        await using(var late=await fixture.Store.OpenAsync(tenant,ct))
        {
            Assert.Equal(1,await reset.Connection.ExecuteAsync(new CommandDefinition("""
                UPDATE execution.migration_plan SET state='Draft',version=version+1,validation_token=NULL,validation_actor_id=NULL,
                    updated_at=clock_timestamp() WHERE tenant_id=@tenant AND id=@id AND state='Validating'
                """,new{tenant,id=resetRace.Id},reset.Transaction,cancellationToken:ct)));
            var inserting=late.Connection.ExecuteAsync(new CommandDefinition(ItemInsert,
                ItemArgs(resetRace,Guid.NewGuid(),first,first.NaturalIdentity,null,null),late.Transaction,cancellationToken:ct));
            var committed=false;
            try
            {
                Assert.True(await WaitForBlockOrCompletionAsync(late.Connection.ProcessID,reset.Connection.ProcessID,inserting),
                    "Item insert must wait on the header reset");
                await reset.CommitAsync(ct);committed=true;
                var denied=await Assert.ThrowsAsync<PostgresException>(async()=>await inserting.WaitAsync(TimeSpan.FromSeconds(7),ct));
                Assert.Equal(PostgresErrorCodes.CheckViolation,denied.SqlState);
                Assert.Equal("bundle_item_requires_validation",denied.MessageText);
            }
            finally
            {
                if(!committed)await reset.Transaction.RollbackAsync(CancellationToken.None);
                try{await inserting.WaitAsync(TimeSpan.FromSeconds(7),ct);}catch(Exception) when(inserting.IsCompleted){ }
            }
        }
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.migration_item WHERE tenant_id=@tenant AND plan_id=@id",new{tenant,id=resetRace.Id}));

        // Reverse order. A legitimate detail written during validation holds header SHARE, so a
        // concurrently initiated finalization cannot seal while that insert is still in-flight.
        var ordered=await CreatePlanAsync();
        await BeginValidationAsync(ordered.Id);
        var (orderingItem,orderingDigest)=await InsertHeldItemsAndManifestAsync(ordered);
        await using(var detail=await fixture.Store.OpenAsync(tenant,ct))
        await using(var seal=await fixture.Store.OpenAsync(tenant,ct))
        {
            await detail.Connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO execution.bundle_item_evidence(tenant_id,plan_id,item_id,item_entity,member_id,snapshot_id,entity,row_number,record_hash,purpose)
                VALUES(@tenant,@plan,@item,'learner',@member,@snapshot,'learner',@row,@hash,'source_comparison')
                """,new{tenant,plan=ordered.Id,item=orderingItem,member=ordered.TmsMember,snapshot=tms.Id,row=first.RowNumber,hash=first.Hash},
                detail.Transaction,cancellationToken:ct));
            var finalizing=FinalizeAsync(seal,ordered.Id,orderingDigest);
            var detailCommitted=false;
            try
            {
                var waiting=await WaitForBlockOrCompletionAsync(seal.Connection.ProcessID,detail.Connection.ProcessID,finalizing);
                if(!waiting) errors.Add("header finalization passed while detail insert held");
                await detail.CommitAsync(ct);detailCommitted=true;
                await finalizing.WaitAsync(TimeSpan.FromSeconds(7),ct);
                await seal.CommitAsync(ct);
            }
            finally
            {
                if(!detailCommitted)await detail.Transaction.RollbackAsync(CancellationToken.None);
                try{await finalizing.WaitAsync(TimeSpan.FromSeconds(7),ct);}catch(Exception) when(finalizing.IsCompleted){ }
            }
        }

        // A newer LMS export must NOT become current while validation holds source admission.
        // The successor is privileged synthetic fixture data in Profiling, not application happy-path import.
        var stale=await CreatePlanAsync();
        var successor=Guid.NewGuid(); var directSealed=Guid.NewGuid(); var lease=Guid.NewGuid();
        await owner.ExecuteAsync("""
            INSERT INTO sources.snapshot(tenant_id,id,dataset_id,snapshot_version,revision,state,object_key,content_hash,
               content_length,encoding,delimiter,parser_version,schema_digest,read_count,accepted_count,rejected_count,checkpoint_row,
               requested_by,lease_token,lease_until)
            SELECT tenant_id,@successor,dataset_id,snapshot_version+1,3,'Profiling',@objectKey,content_hash,
               content_length,encoding,delimiter,parser_version,schema_digest,read_count,accepted_count,rejected_count,checkpoint_row,
               requested_by,@lease,clock_timestamp()+interval '3 minutes'
            FROM sources.snapshot WHERE tenant_id=@tenant AND id=@original;
            INSERT INTO sources.schema_field SELECT tenant_id,@successor,ordinal,name FROM sources.schema_field WHERE tenant_id=@tenant AND snapshot_id=@original;
            INSERT INTO sources.source_record(tenant_id,snapshot_id,row_number,external_id,source_version,content_hash,payload,formats,natural_identity,identity_problem)
            SELECT tenant_id,@successor,row_number,external_id,source_version,content_hash,payload,formats,natural_identity,identity_problem
              FROM sources.source_record WHERE tenant_id=@tenant AND snapshot_id=@original;
            INSERT INTO sources.field_profile(tenant_id,snapshot_id,ordinal,data_type,missing_count,null_count,empty_count,placeholder_count,
              value_count,distinct_count,candidate_key,classified_personal)
            SELECT tenant_id,@successor,ordinal,data_type,missing_count,null_count,empty_count,placeholder_count,
              value_count,distinct_count,candidate_key,classified_personal FROM sources.field_profile WHERE tenant_id=@tenant AND snapshot_id=@original;
            """,new{tenant,successor,original=lms.Id,lease,objectKey=$"{tenant:N}/snapshots/{successor:N}"});
        await ExpectRejectedAsync("""
            INSERT INTO sources.snapshot(tenant_id,id,dataset_id,snapshot_version,state,object_key,content_hash,content_length,
                  encoding,delimiter,parser_version,schema_digest,requested_by,sealed_at)
            SELECT tenant_id,@directSealed,dataset_id,snapshot_version+2,'Sealed',@objectKey,content_hash,content_length,
                  encoding,delimiter,parser_version,schema_digest,requested_by,clock_timestamp()
            FROM sources.snapshot WHERE tenant_id=@tenant AND id=@original
            """,new{tenant,directSealed,original=lms.Id,objectKey=$"{tenant:N}/snapshots/{directSealed:N}"},
            PostgresErrorCodes.CheckViolation,"typed_sealed_insert_not_allowed","direct typed Sealed insert");

        await using(var barrier=await fixture.Store.OpenAsync(tenant,ct))
        {
            await SourcesService.LockAdmissionAsync(barrier,ct);
            Assert.True(await barrier.Connection.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT execution.bundle_inputs_current_014(@tenant,@plan)",new{tenant,plan=stale.Id},barrier.Transaction,cancellationToken:ct)));
            await ExpectRejectedAsync(SealSourceSql,new{tenant,successor},PostgresErrorCodes.LockNotAvailable,
                "source_admission_busy","source seal while validation holds advisory");
            await barrier.CommitAsync(ct);
        }
        Assert.Equal("Profiling",await owner.ExecuteScalarAsync<string>("SELECT state FROM sources.snapshot WHERE tenant_id=@tenant AND id=@successor",new{tenant,successor}));
        await using(var writer=await fixture.Store.OpenAsync(tenant,ct))
        {
            Assert.Equal(1,await writer.Connection.ExecuteAsync(new CommandDefinition(SealSourceSql,new{tenant,successor},writer.Transaction,cancellationToken:ct)));
            await writer.CommitAsync(ct);
        }
        await ExpectRejectedAsync(BeginSql,new{tenant,actor,plan=stale.Id,token=Guid.NewGuid()},
            PostgresErrorCodes.CheckViolation,"bundle_scope_changed","new sealed LMS invalidates old bundle");
        Assert.Equal("Draft",await owner.ExecuteScalarAsync<string>("SELECT state FROM execution.migration_plan WHERE tenant_id=@tenant AND id=@id",new{tenant,id=stale.Id}));
        // Child rows have a separate FK/RLS race: a snapshot state UPDATE may use a
        // non-key tuple lock compatible with a child FK key-share unless child checks hold SHARE.
        var childFirst=Guid.NewGuid();var sealFirst=Guid.NewGuid();
        await SeedImportingAsync(childFirst,1);
        await SeedImportingAsync(sealFirst,2);
        await using(var child=await fixture.Store.OpenAsync(tenant,ct))
        await using(var seal=await fixture.Store.OpenAsync(tenant,ct))
        {
            Assert.Equal(1,await AddLateChildAsync(child,childFirst));
            var moving=MoveProfilingAsync(seal,childFirst);
            var childDone=false;
            try
            {
                var waiting=await WaitForBlockOrCompletionAsync(seal.Connection.ProcessID,child.Connection.ProcessID,moving);
                if(!waiting)
                {
                    Assert.Equal(1,await moving.WaitAsync(TimeSpan.FromSeconds(7),ct));
                    Assert.Equal(1,await seal.Connection.ExecuteAsync(new CommandDefinition(SealSourceSql,
                      new{tenant,successor=childFirst},seal.Transaction,cancellationToken:ct)));
                    await seal.CommitAsync(ct);
                    await child.CommitAsync(ct);childDone=true;
                    Assert.Equal(2,await CountRowsAsync(childFirst));
                    errors.Add("typed child insertion committed after snapshot sealed");
                }
                else
                {
                    // A valid importer updates accounting atomically; this raw unaccounted insert is rolled back.
                    await child.Transaction.RollbackAsync(ct);childDone=true;
                    Assert.Equal(1,await moving.WaitAsync(TimeSpan.FromSeconds(7),ct));
                    Assert.Equal(1,await seal.Connection.ExecuteAsync(new CommandDefinition(SealSourceSql,
                      new{tenant,successor=childFirst},seal.Transaction,cancellationToken:ct)));
                    await seal.CommitAsync(ct);
                    Assert.Equal(1,await CountRowsAsync(childFirst));
                }
            }
            finally
            {
                if(!childDone)await child.Transaction.RollbackAsync(CancellationToken.None);
                try{await moving.WaitAsync(TimeSpan.FromSeconds(7),ct);}catch(Exception) when(moving.IsCompleted){ }
            }
        }
        await using(var seal=await fixture.Store.OpenAsync(tenant,ct))
        await using(var child=await fixture.Store.OpenAsync(tenant,ct))
        {
            Assert.Equal(1,await MoveProfilingAsync(seal,sealFirst));
            Assert.Equal(1,await seal.Connection.ExecuteAsync(new CommandDefinition(SealSourceSql,
              new{tenant,successor=sealFirst},seal.Transaction,cancellationToken:ct)));
            var arriving=AddLateChildAsync(child,sealFirst);
            var sealedCommit=false;
            try
            {
                var waiting=await WaitForBlockOrCompletionAsync(child.Connection.ProcessID,seal.Connection.ProcessID,arriving);
                if(!waiting)
                {
                    Assert.Equal(1,await arriving.WaitAsync(TimeSpan.FromSeconds(7),ct));
                    await seal.CommitAsync(ct);sealedCommit=true;
                    await child.CommitAsync(ct);
                    Assert.Equal(2,await CountRowsAsync(sealFirst));
                    errors.Add("typed child insertion passed behind in-flight snapshot seal");
                }
                else
                {
                    await seal.CommitAsync(ct);sealedCommit=true;
                    var ex=await Assert.ThrowsAsync<PostgresException>(async()=>await arriving.WaitAsync(TimeSpan.FromSeconds(7),ct));
                    Assert.Equal(PostgresErrorCodes.CheckViolation,ex.SqlState);
                    Assert.Equal("typed_snapshot_child_stage_invalid",ex.MessageText);
                    Assert.Equal(1,await CountRowsAsync(sealFirst));
                }
            }
            finally
            {
                if(!sealedCommit)await seal.Transaction.RollbackAsync(CancellationToken.None);
                try{await arriving.WaitAsync(TimeSpan.FromSeconds(7),ct);}catch(Exception) when(arriving.IsCompleted){ }
            }
        }
        Assert.Equal(0,await owner.ExecuteScalarAsync<int>("SELECT count(*)::int FROM execution.target_effect WHERE tenant_id=@tenant",new{tenant}));
        Assert.True(errors.Count==0,string.Join("; ",errors));

        async Task SeedImportingAsync(Guid id,int offset)
        {
            await owner.ExecuteAsync("""
                INSERT INTO sources.snapshot(tenant_id,id,dataset_id,snapshot_version,revision,state,object_key,content_hash,
                  content_length,encoding,delimiter,parser_version,schema_digest,read_count,accepted_count,rejected_count,checkpoint_row,
                  requested_by,lease_token,lease_until)
                SELECT tenant_id,@id,dataset_id,snapshot_version+@offset,3,'Importing',@objectKey,content_hash,content_length,
                  encoding,delimiter,parser_version,schema_digest,read_count,accepted_count,rejected_count,checkpoint_row,
                  requested_by,@lease,clock_timestamp()+interval '3 minutes'
                FROM sources.snapshot WHERE tenant_id=@tenant AND id=@clean;
                INSERT INTO sources.schema_field SELECT tenant_id,@id,ordinal,name FROM sources.schema_field WHERE tenant_id=@tenant AND snapshot_id=@clean;
                INSERT INTO sources.source_record(tenant_id,snapshot_id,row_number,external_id,source_version,content_hash,payload,formats,natural_identity,identity_problem)
                SELECT tenant_id,@id,row_number,external_id,source_version,content_hash,payload,formats,natural_identity,identity_problem
                  FROM sources.source_record WHERE tenant_id=@tenant AND snapshot_id=@clean;
                INSERT INTO sources.field_profile(tenant_id,snapshot_id,ordinal,data_type,missing_count,null_count,empty_count,placeholder_count,
                  value_count,distinct_count,candidate_key,classified_personal)
                SELECT tenant_id,@id,ordinal,data_type,missing_count,null_count,empty_count,placeholder_count,
                  value_count,distinct_count,candidate_key,classified_personal FROM sources.field_profile WHERE tenant_id=@tenant AND snapshot_id=@clean;
                """,new{tenant,id,offset,clean=successor,lease=Guid.NewGuid(),objectKey=$"{tenant:N}/snapshots/{id:N}"});
        }
        Task<int> AddLateChildAsync(ScopedTransaction tx,Guid id)=>tx.Connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO sources.source_record(tenant_id,snapshot_id,row_number,external_id,source_version,content_hash,payload,formats,natural_identity)
            VALUES(@tenant,@id,3,'SYNTHETIC-LATE',1,@hash,'{}'::jsonb,'{}'::jsonb,'000009')
            """,new{tenant,id,hash=new string('c',64)},tx.Transaction,cancellationToken:ct));
        Task<int> MoveProfilingAsync(ScopedTransaction tx,Guid id)=>tx.Connection.ExecuteAsync(new CommandDefinition("""
            UPDATE sources.snapshot SET state='Profiling',revision=revision+1 WHERE tenant_id=@tenant AND id=@id AND state='Importing'
            """,new{tenant,id},tx.Transaction,cancellationToken:ct));
        Task<int> CountRowsAsync(Guid id)=>owner.ExecuteScalarAsync<int>(
            "SELECT count(*)::int FROM sources.source_record WHERE tenant_id=@tenant AND snapshot_id=@id",new{tenant,id});

        async Task<SealedSnapshot> ImportAsync(string name,string system,string entity,string csv)
        {
            var connection=await fixture.Service.CreateConnectionAsync(fixture.EngineerA,new(name,"CsvSource",SourceSystem:system,EntityKind:entity),ct);
            await using var stream=new MemoryStream(Encoding.UTF8.GetBytes(csv));
            await using var raw=await RawFile.ReadAsync(stream,fixture.Limits.MaxUploadBytes,ct);
            var uploaded=await fixture.Service.UploadAsync(fixture.EngineerA,name,connection.Id,new("utf-8",','),raw,null,ct);
            Assert.True(await new ImportJobHandler(fixture.Store,fixture.Objects,fixture.Limits).ProcessOneAsync(tenant,ct));
            return await fixture.Reader.FindSealedAsync(tenant,uploaded.Id,ct)??throw new InvalidOperationException("Fixture not sealed");
        }
        async Task<PlanFixture> CreatePlanAsync()
        {
            var plan=Guid.NewGuid(); var tmsMember=Guid.NewGuid();var lmsMember=Guid.NewGuid();
            await using var tx=await fixture.Store.OpenAsync(tenant,ct);
            await tx.Connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO execution.migration_plan(tenant_id,id,created_by,plan_shape,target_connection_id,target_namespace,
                    namespace_id,target_contract,target_atomic,target_keyed,target_retention_seconds,business_policy_revision_id,
                    business_policy_revision,business_policy_digest,bundle_member_count,bundle_manifest_hash,typed_contract,typed_atomic,
                    typed_parent_atomic,typed_keyed,typed_retention_seconds,typed_writable_kinds)
                VALUES(@tenant,@plan,@actor,2,@target,'primary',@ns,'sim-learner-v1',true,true,86400,@policyId,
                    @policyRev,@policyDigest,2,@manifest,'sim-typed-v2',true,true,true,86400,ARRAY['course','enrollment'])
                """,new{tenant,plan,actor,target=target.Id,ns,policyId=policy.RevisionId,policyRev=policy.Revision,
                policyDigest=policy.Digest,manifest=new string('b',64)},tx.Transaction,cancellationToken:ct));
            await AddMemberAsync(tms.Id,tmsMember,"write_input",mapping.Id,mapping.PublishedVersion,mapping.Hash);
            await AddMemberAsync(lms.Id,lmsMember,"source_evidence",null,null,null);
            await tx.CommitAsync(ct);
            return new(plan,tmsMember,lmsMember);

            Task<int> AddMemberAsync(Guid snapshot,Guid member,string role,Guid? map,long? version,string? digest)=>
                tx.Connection.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO execution.plan_input_member(tenant_id,plan_id,id,source_connection_id,source_system,entity,snapshot_id,snapshot_hash,
                      snapshot_revision,schema_version,schema_digest,parser_version,projection_revision,input_role,mapping_id,mapping_version,mapping_hash,
                      dataset_id,accepted_rows,rejected_rows,content_bytes)
                    SELECT tenant_id,@plan,@member,source_connection_id,source_system,entity_kind,id,content_hash,revision,snapshot_version,schema_digest,
                      parser_version,'typed-csv-v1',@role,CAST(@map AS uuid),CAST(@version AS bigint),CAST(@digest AS text),
                      dataset_id,accepted_count,rejected_count,content_length FROM sources.snapshot WHERE tenant_id=@tenant AND id=@snapshot
                    """,new{tenant,plan,member,snapshot,role,map,version,digest},tx.Transaction,cancellationToken:ct));
        }
        async Task BeginValidationAsync(Guid id)
        {
            await using var tx=await fixture.Store.OpenAsync(tenant,ct);
            Assert.Equal(1,await tx.Connection.ExecuteAsync(new CommandDefinition(BeginSql,new{tenant,actor,plan=id,token=Guid.NewGuid()},
                tx.Transaction,cancellationToken:ct)));
            await tx.CommitAsync(ct);
        }
        object ItemArgs(PlanFixture p,Guid item,SourceRecordRef row,string? identity,Guid? conflict,long? caseVersion)=>
            new{tenant,item,plan=p.Id,member=p.TmsMember,snapshot=tms.Id,row=row.RowNumber,hash=row.Hash,external=row.ExternalId,
                identity,conflict,caseVersion};
        async Task<(Guid ItemId,string ManifestDigest)> InsertHeldItemsAndManifestAsync(PlanFixture p)
        {
            await using var tx=await fixture.Store.OpenAsync(tenant,ct);
            var itemIds=rows.Select(_=>Guid.NewGuid()).ToArray();
            for(var i=0;i<rows.Count;i++)
                await tx.Connection.ExecuteAsync(new CommandDefinition(ItemInsert,
                    ItemArgs(p,itemIds[i],rows[i],rows[i].NaturalIdentity,null,null),tx.Transaction,cancellationToken:ct));
            var bytes=Encoding.UTF8.GetBytes("{\"contract\":\"synthetic-raw-guard-fixture\"}");
            var digest=Convert.ToHexStringLower(SHA256.HashData(bytes));
            await tx.Connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO execution.bundle_plan_manifest(tenant_id,plan_id,contract,canonical_bytes,digest)
                VALUES(@tenant,@plan,'coaequo-bundle-logical-v1',@bytes,@digest)
                """,new{tenant,plan=p.Id,bytes,digest},tx.Transaction,cancellationToken:ct));
            await tx.CommitAsync(ct);
            return (itemIds[0],digest);
        }
        Task<int> FinalizeAsync(ScopedTransaction tx,Guid id,string digest)=>
            tx.Connection.ExecuteAsync(new CommandDefinition("""
                UPDATE execution.migration_plan SET state='Validated',version=version+1,validation_token=NULL,validation_actor_id=NULL,
                  content_hash=@digest,total=@count,held=@count,eligible=0,updated_at=clock_timestamp()
                WHERE tenant_id=@tenant AND id=@id
                """,new{tenant,id,digest,count=rows.Count},tx.Transaction,cancellationToken:ct));
        async Task ExpectRejectedAsync(string sql,object args,string state,string? reason,string description)
        {
            await using var tx=await fixture.Store.OpenAsync(tenant,ct);
            await tx.Connection.ExecuteAsync(new CommandDefinition("SET LOCAL lock_timeout='2s'",transaction:tx.Transaction,cancellationToken:ct));
            try
            {
                await tx.Connection.ExecuteAsync(new CommandDefinition(sql,args,tx.Transaction,cancellationToken:ct));
                errors.Add(description+" unexpectedly accepted");
            }
            catch(PostgresException ex)
            {
                Assert.Equal(state,ex.SqlState);
                if(reason is not null) Assert.Equal(reason,ex.MessageText);
            }
            // Always roll back synthetic attempts, including a RED baseline that unexpectedly accepted.
        }
        async Task<bool> WaitForBlockOrCompletionAsync(int waiter,int blocker,Task command)
        {
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(TimeSpan.FromSeconds(4));
            while(!command.IsCompleted)
            {
                if(await owner.ExecuteScalarAsync<bool>(new CommandDefinition(
                    "SELECT @blocker=ANY(pg_blocking_pids(@waiter))",new{blocker,waiter},cancellationToken:deadline.Token)))return true;
                await Task.Delay(20,deadline.Token);
            }
            return false;
        }
    }
    [Fact]
    public async Task Semantic_reader_lock_accepts_only_current_scoped_reader_grants_and_orders_revocation()
    {
        var ct=TestContext.Current.CancellationToken;
        var tenant=fixture.TenantA;var reader=Guid.NewGuid();var admin=Guid.NewGuid();var steward=Guid.NewGuid();
        await using var owner=new NpgsqlConnection(fixture.Owner);await owner.OpenAsync(ct);
        await owner.ExecuteAsync("""
            INSERT INTO access.account(id,issuer,subject,display_name) VALUES
              (@reader,'reader-guard',@reader::text,'Synthetic reader'),
              (@admin,'reader-guard',@admin::text,'Synthetic administrator'),
              (@steward,'reader-guard',@steward::text,'Synthetic steward');
            INSERT INTO access.membership(tenant_id,actor_id,display_name,roles) VALUES
              (@tenant,@reader,'Synthetic reader',ARRAY['Auditor','Approver','Operator']),
              (@tenant,@admin,'Synthetic administrator',ARRAY['TenantAdmin']),
              (@tenant,@steward,'Synthetic steward',ARRAY['Steward']);
            """,new{tenant,reader,admin,steward});
        await using(var read=await fixture.Store.OpenAsync(tenant,ct))
        await using(var revoke=await fixture.Store.OpenAsync(tenant,ct))
        {
            foreach(var role in new[]{"Auditor","Approver","Operator"})
                Assert.True(await LockAsync(read,tenant,reader,role));
            Assert.True(await LockAsync(read,tenant,fixture.ActorA,"Engineer"));
            Assert.True(await LockAsync(read,tenant,steward,"Steward"));
            Assert.False(await LockAsync(read,tenant,reader,"Engineer"));
            Assert.False(await LockAsync(read,tenant,admin,"TenantAdmin"));
            Assert.False(await LockAsync(read,tenant,admin,"PlatformAdmin"));
            Assert.False(await LockAsync(read,tenant,fixture.ActorB,"Engineer"));
            Assert.False(await LockAsync(read,fixture.TenantB,fixture.ActorB,"Engineer"));
            var revoking=revoke.Connection.ExecuteAsync(new CommandDefinition("""
                UPDATE access.membership SET enabled=false,version=version+1 WHERE tenant_id=@tenant AND actor_id=@reader
                 AND access.actor_has_role(@tenant,@admin,'TenantAdmin')
                """,new{tenant,reader,admin},revoke.Transaction,cancellationToken:ct));
            var readCommitted=false;
            try
            {
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(TimeSpan.FromSeconds(4));
                var blocked=false;
                while(!revoking.IsCompleted)
                {
                    if(await owner.ExecuteScalarAsync<bool>(new CommandDefinition(
                      "SELECT @blocker=ANY(pg_blocking_pids(@waiter))",new{blocker=read.Connection.ProcessID,waiter=revoke.Connection.ProcessID},
                      cancellationToken:deadline.Token))) {blocked=true;break;}
                    await Task.Delay(20,deadline.Token);
                }
                Assert.True(blocked,"Revocation must wait for scoped semantic reader's grant lock");
                await read.CommitAsync(ct);readCommitted=true;
                Assert.Equal(1,await revoking.WaitAsync(TimeSpan.FromSeconds(7),ct));
                await revoke.Connection.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO audit.audit_event(tenant_id,id,actor_id,action,subject_id,reason)
                    VALUES(@tenant,@id,@admin,'member.roles_changed',@reader,'Synthetic reader revocation')
                    """,new{tenant,id=Guid.CreateVersion7(),admin,reader},revoke.Transaction,cancellationToken:ct));
                await revoke.CommitAsync(ct);
            }
            finally
            {
                if(!readCommitted)await read.Transaction.RollbackAsync(CancellationToken.None);
                try{await revoking.WaitAsync(TimeSpan.FromSeconds(7),ct);}catch(Exception) when(revoking.IsCompleted){ }
            }
        }
        await using(var after=await fixture.Store.OpenAsync(tenant,ct))
            Assert.False(await LockAsync(after,tenant,reader,"Approver"));

        Task<bool> LockAsync(ScopedTransaction tx,Guid scopeTenant,Guid scopeActor,string role)=>
            tx.Connection.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT review.lock_bundle_reader(@scopeTenant,@scopeActor,@role)",
                new{scopeTenant,scopeActor,role},tx.Transaction,cancellationToken:ct));
    }
    private const string ItemInsert="""
        INSERT INTO execution.migration_item(tenant_id,id,plan_id,plan_shape,entity,input_member_id,source_snapshot_id,source_row,source_hash,
          source_external_id,identity,operation,state,reason,bundle_conflict_case_id,bundle_conflict_case_version)
        VALUES(@tenant,@item,@plan,2,'learner',@member,@snapshot,@row,@hash,@external,@identity,'none','Held','synthetic_guard',
           CAST(@conflict AS uuid),CAST(@caseVersion AS bigint))
        """;
    private const string BeginSql="""
        UPDATE execution.migration_plan SET state='Validating',version=version+1,validation_token=@token,validation_actor_id=@actor,
           updated_at=clock_timestamp() WHERE tenant_id=@tenant AND id=@plan AND state='Draft'
        """;
    private const string SealSourceSql="""
        UPDATE sources.snapshot SET state='Sealed',revision=revision+1,lease_token=NULL,lease_until=NULL,sealed_at=clock_timestamp()
        WHERE tenant_id=@tenant AND id=@successor AND state='Profiling'
        """;
    private sealed record PlanFixture(Guid Id,Guid TmsMember,Guid LmsMember);
    private sealed class GuardOutcome(Guid ns):ITargetOutcomeReader
    {
        public Task<TargetCapability> GetCapabilityAsync(Guid tenantId,string alias,CancellationToken ct)=>
            Task.FromResult(new TargetCapability(ns,"sim-learner-v1",true,86400,true,false));
        public Task<TargetLookup> LookupAsync(Guid tenantId,string alias,Guid namespaceId,string identity,CancellationToken ct)=>
            throw new InvalidOperationException("Raw guard fixture must not look up or write target data");
    }
}
