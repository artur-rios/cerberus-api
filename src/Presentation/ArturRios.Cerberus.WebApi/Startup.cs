using ArturRios.Cerberus.Command.Accounts;
using ArturRios.Cerberus.Command.Authentication;
using ArturRios.Cerberus.Command.Collections;
using ArturRios.Cerberus.Command.Folders;
using ArturRios.Cerberus.Command.Identity;
using ArturRios.Cerberus.Command.Offline;
using ArturRios.Cerberus.Command.Profiles;
using ArturRios.Cerberus.Command.Protection;
using ArturRios.Cerberus.Command.Records;
using ArturRios.Cerberus.Command.Software;
using ArturRios.Cerberus.Command.Trash;
using ArturRios.Cerberus.Data;
using ArturRios.Cerberus.Data.Accounts;
using ArturRios.Cerberus.Data.Collections;
using ArturRios.Cerberus.Data.Configuration;
using ArturRios.Cerberus.Data.Erasure;
using ArturRios.Cerberus.Data.Folders;
using ArturRios.Cerberus.Data.Identity;
using ArturRios.Cerberus.Data.Offline;
using ArturRios.Cerberus.Data.Operations;
using ArturRios.Cerberus.Data.Profiles;
using ArturRios.Cerberus.Data.Protection;
using ArturRios.Cerberus.Data.Records;
using ArturRios.Cerberus.Data.Software;
using ArturRios.Cerberus.Data.Trash;
using ArturRios.Cerberus.Domain.Accounts;
using ArturRios.Cerberus.Domain.Collections;
using ArturRios.Cerberus.Domain.Folders;
using ArturRios.Cerberus.Domain.Identity;
using ArturRios.Cerberus.Domain.Offline;
using ArturRios.Cerberus.Domain.Operations;
using ArturRios.Cerberus.Domain.Profiles;
using ArturRios.Cerberus.Domain.Protection;
using ArturRios.Cerberus.Domain.Records;
using ArturRios.Cerberus.Domain.Software;
using ArturRios.Cerberus.Domain.Trash;
using ArturRios.Cerberus.Query.Accounts;
using ArturRios.Cerberus.Query.Collections;
using ArturRios.Cerberus.Query.Folders;
using ArturRios.Cerberus.Query.Offline;
using ArturRios.Cerberus.Query.Profiles;
using ArturRios.Cerberus.Query.Protection;
using ArturRios.Cerberus.Query.Records;
using ArturRios.Cerberus.Query.Software;
using ArturRios.Cerberus.Query.Trash;
using ArturRios.Cerberus.Shared.Configuration;
using ArturRios.Cerberus.Shared.Identity;
using ArturRios.Cerberus.Shared.Operations;
using ArturRios.Cerberus.WebApi.Configuration;
using ArturRios.Cerberus.WebApi.Middleware;
using ArturRios.Cerberus.WebApi.Operations;
using ArturRios.Mediator.Command;
using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mediator.Query;
using ArturRios.Mediator.Query.Interfaces;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Serilog;
using Serilog.Events;
using Serilog.Formatting.Json;

namespace ArturRios.Cerberus.WebApi;

public static class Startup
{
    public static WebApplication CreateApplication(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        var options = CerberusConfiguration.Load(builder.Configuration);
        var result = new CerberusOptionsValidator(production: !builder.Environment.IsEnvironment("local")).Validate(null, options);
        if (result.Failed)
        {
            throw new OptionsValidationException(nameof(CerberusOptions), typeof(CerberusOptions), result.Failures);
        }

        var database = PostgresConfiguration.Validate(options.ConnectionString);
        if (database.Failed)
        {
            throw new OptionsValidationException(nameof(CerberusOptions), typeof(CerberusOptions), database.Failures);
        }

        // Do not load arbitrary logging enrichers/sinks from request-controlled configuration.
        builder.Logging.ClearProviders();
        builder.Services.AddSerilog(configuration => configuration.MinimumLevel.Information().Enrich.FromLogContext()
            // Framework/HTTP/EF events can carry URLs, identifiers and exception payloads.
            // Only our deliberately redacted events enter the production sink.
            .Filter.ByIncludingOnly(log => log.Properties.TryGetValue("SourceContext", out var source)
                && source is ScalarValue { Value: string category } && category.StartsWith("ArturRios.Cerberus.", StringComparison.Ordinal))
            .WriteTo.Console(new JsonFormatter()));
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(TimeProvider.System);
        // Heimdall's signing keys, fetched by a client of their own that sends no credential and follows no redirect:
        // HeimdallJwks bounds the fetch (its time, its size, once a minute) and fetches nothing until a token needs it.
        builder.Services.AddHttpClient(HeimdallJwks.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .RemoveAllLoggers();
        builder.Services.AddSingleton<HeimdallJwks>();
        builder.Services.AddSingleton<HeimdallTokenValidator>();
        builder.Services.AddSingleton<HeimdallApplicationTokenValidator>();
        builder.Services.AddScoped<CommandMediator>();
        builder.Services.AddScoped<QueryMediator>();
        builder.Services.AddScoped<IQueryHandlerAsync<GetAccountQuery, AccountOutput>, GetAccountHandler>();
        builder.Services.AddScoped<IAccountReadStore, AccountReadStore>();
        builder.Services.AddScoped<IAccountExportStore, Data.Accounts.Export.AccountExportStore>();
        builder.Services.AddScoped<IQueryHandlerAsync<ExportAccountQuery, AccountExportOutput>, ExportAccountHandler>();
        builder.Services.AddScoped<IAccountDeletionStore, AccountDeletionStore>();
        builder.Services.AddScoped<ICommandHandlerAsync<DeleteAccountCommand, AccountDeletionOutput>, DeleteAccountHandler>();
        builder.Services.AddScoped<IAccountClosureStore, AccountClosureStore>();
        builder.Services.AddScoped<IAccountClosureCancellationStore, AccountClosureCancellationStore>();
        builder.Services.AddScoped<IAccountClosureRecoveryStore, AccountClosureRecoveryStore>();
        builder.Services.AddScoped<ICommandHandlerAsync<CancelAccountClosureCommand, AccountClosureCancellationOutput>, CancelAccountClosureHandler>();
        builder.Services.AddScoped<ICommandHandlerAsync<ClosureRecoveryLoginCommand, ClosureRecoveryAuthenticationOutput>, ClosureRecoveryAuthenticationHandler>();
        builder.Services.AddScoped<ICommandHandlerAsync<ClosureRecoveryVerifyChallengeCommand, ClosureRecoveryAuthenticationOutput>, ClosureRecoveryAuthenticationHandler>();
        builder.Services.AddScoped<ICommandHandlerAsync<RequestAccountClosureCommand, AccountClosureOutput>, RequestAccountClosureHandler>();
        builder.Services.AddScoped<IQueryHandlerAsync<GetOfflinePolicyQuery, OfflinePolicyOutput>, GetOfflinePolicyHandler>();
        builder.Services.AddScoped<IOfflinePolicyReadStore, OfflinePolicyReadStore>();
        builder.Services.AddScoped<Domain.Sync.ISyncDownloadStore, Data.Sync.SyncDownloadStore>();
        builder.Services.AddScoped<Domain.Sync.ISyncEditsStore, Data.Sync.SyncEditsStore>();
        builder.Services.AddScoped<ICommandHandlerAsync<Command.Sync.UploadSyncEditsCommand, Command.Sync.SyncEditsOutput>, Command.Sync.UploadSyncEditsHandler>();
        builder.Services.AddSingleton<Query.Sync.SyncCursor>();
        builder.Services.AddScoped<IQueryHandlerAsync<Query.Sync.DownloadSyncChangesQuery, Query.Sync.SyncChangesOutput>, Query.Sync.DownloadSyncChangesHandler>();
        builder.Services.AddScoped<IOfflinePolicyUpdateStore, OfflinePolicyUpdateStore>();
        builder.Services.AddSingleton<IOfflineLeaseSigner, Shared.Offline.OfflineLeaseSigner>();
        builder.Services.AddScoped<IOfflineAuthorizationStore, OfflineAuthorizationStore>();
        builder.Services.AddScoped<IValidator<RenewOfflineAuthorizationCommand>, RenewOfflineAuthorizationValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<RenewOfflineAuthorizationCommand, OfflineAuthorizationOutput>, RenewOfflineAuthorizationHandler>();
        builder.Services.AddScoped<IValidator<SetOfflinePolicyCommand>, SetOfflinePolicyValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<SetOfflinePolicyCommand, SetOfflinePolicyOutput>, SetOfflinePolicyHandler>();
        builder.Services.AddScoped<IAccountUpdateStore, AccountUpdateStore>();
        builder.Services.AddScoped<IRecordCreateStore, RecordCreateStore>();
        builder.Services.AddScoped<ICollectionCreateStore, CollectionCreateStore>();
        builder.Services.AddScoped<ICollectionUpdateStore, CollectionUpdateStore>();
        builder.Services.AddScoped<ICollectionTrashStore, CollectionTrashStore>();
        builder.Services.AddScoped<ICollectionMembershipStore, CollectionMembershipStore>();
        builder.Services.AddScoped<ICollectionGrantStore, CollectionGrantStore>();
        builder.Services.AddScoped<ISoftwareGrantStore, SoftwareGrantStore>();
        builder.Services.AddScoped<ISoftwareSecretStore, SoftwareSecretStore>();
        builder.Services.AddScoped<IQueryHandlerAsync<GetSoftwareSecretQuery, SoftwareSecretOutput>, GetSoftwareSecretHandler>();
        builder.Services.AddScoped<ISoftwareGrantRevocationStore, SoftwareGrantRevocationStore>();
        builder.Services.AddScoped<IValidator<RevokeSoftwareAccessCommand>, RevokeSoftwareAccessValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<RevokeSoftwareAccessCommand, RevokeSoftwareAccessOutput>, RevokeSoftwareAccessHandler>();
        builder.Services.AddScoped<IValidator<GrantSoftwareAccessCommand>, GrantSoftwareAccessValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<GrantSoftwareAccessCommand, GrantSoftwareAccessOutput>, GrantSoftwareAccessHandler>();
        builder.Services.AddScoped<ICollectionGrantRevocationStore, CollectionGrantRevocationStore>();
        builder.Services.AddScoped<IValidator<RevokeCollectionAccessCommand>, RevokeCollectionAccessValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<RevokeCollectionAccessCommand, RevokeCollectionAccessOutput>, RevokeCollectionAccessHandler>();
        builder.Services.AddScoped<ICollectionGrantChangeStore, CollectionGrantChangeStore>();
        builder.Services.AddScoped<IValidator<ChangeCollectionAccessCommand>, ChangeCollectionAccessValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<ChangeCollectionAccessCommand, ChangeCollectionAccessOutput>, ChangeCollectionAccessHandler>();
        builder.Services.AddScoped<IValidator<GrantCollectionAccessCommand>, GrantCollectionAccessValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<GrantCollectionAccessCommand, GrantCollectionAccessOutput>, GrantCollectionAccessHandler>();
        builder.Services.AddScoped<IValidator<SetCollectionMembershipCommand>, SetCollectionMembershipValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<SetCollectionMembershipCommand, SetCollectionMembershipOutput>, SetCollectionMembershipHandler>();
        builder.Services.AddScoped<IValidator<DeleteCollectionCommand>, DeleteCollectionValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<DeleteCollectionCommand, DeleteCollectionOutput>, DeleteCollectionHandler>();
        builder.Services.AddScoped<IValidator<UpdateCollectionCommand>, UpdateCollectionValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<UpdateCollectionCommand, UpdateCollectionOutput>, UpdateCollectionHandler>();
        builder.Services.AddScoped<ICollectionListStore, CollectionListStore>();
        builder.Services.AddScoped<ICollectionReadStore, CollectionReadStore>();
        builder.Services.AddScoped<IQueryHandlerAsync<GetCollectionQuery, CollectionDetailsOutput>, GetCollectionHandler>();
        builder.Services.AddSingleton<CollectionListCursor>();
        builder.Services.AddScoped<IQueryHandlerAsync<ListCollectionsQuery, CollectionListOutput>, ListCollectionsHandler>();
        builder.Services.AddScoped<IValidator<CreateCollectionCommand>, CreateCollectionValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<CreateCollectionCommand, CreateCollectionOutput>, CreateCollectionHandler>();
        builder.Services.AddScoped<IFolderCreateStore, FolderCreateStore>();
        builder.Services.AddScoped<IFolderListStore, FolderListStore>();
        builder.Services.AddScoped<IFolderReadStore, FolderReadStore>();
        builder.Services.AddScoped<IFolderMoveStore, FolderMoveStore>();
        builder.Services.AddScoped<IValidator<MoveFolderCommand>, MoveFolderValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<MoveFolderCommand, MoveFolderOutput>, MoveFolderHandler>();
        builder.Services.AddScoped<IFolderUpdateStore, FolderUpdateStore>();
        builder.Services.AddScoped<IValidator<UpdateFolderCommand>, UpdateFolderValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<UpdateFolderCommand, UpdateFolderOutput>, UpdateFolderHandler>();
        builder.Services.AddSingleton<FolderListCursor>();
        builder.Services.AddScoped<IQueryHandlerAsync<ListFoldersQuery, FolderListOutput>, ListFoldersHandler>();
        builder.Services.AddScoped<IQueryHandlerAsync<GetFolderQuery, FolderDetailsOutput>, GetFolderHandler>();
        builder.Services.AddScoped<IValidator<CreateFolderCommand>, CreateFolderValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<CreateFolderCommand, CreateFolderOutput>, CreateFolderHandler>();
        builder.Services.AddScoped<ITrashListStore, TrashListStore>();
        builder.Services.AddScoped<ITrashRestoreStore, TrashRestoreStore>();
        builder.Services.AddScoped<ITrashEmptyStore, TrashEmptyStore>();
        builder.Services.AddScoped<IValidator<EmptyTrashCommand>, EmptyTrashValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<EmptyTrashCommand, EmptyTrashOutput>, EmptyTrashHandler>();
        builder.Services.AddScoped<IRetentionHandler, TrashPurgeHandler>();
        builder.Services.AddScoped<IRetentionHandler, TrashExpiryHandler>();
        builder.Services.AddScoped<IValidator<RestoreTrashCommand>, RestoreTrashValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<RestoreTrashCommand, RestoreTrashOutput>, RestoreTrashHandler>();
        builder.Services.AddScoped<IRecordListStore, RecordListStore>();
        builder.Services.AddScoped<IRecordReadStore, RecordReadStore>();
        builder.Services.AddScoped<IRecordMoveStore, RecordMoveStore>();
        builder.Services.AddScoped<IValidator<MoveRecordCommand>, MoveRecordValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<MoveRecordCommand, MoveRecordOutput>, MoveRecordHandler>();
        builder.Services.AddScoped<IRecordPermanentDeleteStore, RecordPermanentDeleteStore>();
        builder.Services.AddScoped<IValidator<PermanentlyDeleteRecordCommand>, PermanentlyDeleteRecordValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<PermanentlyDeleteRecordCommand, PermanentlyDeleteRecordOutput>, PermanentlyDeleteRecordHandler>();
        builder.Services.AddScoped<IRetentionHandler, RecordPurgeHandler>();
        builder.Services.AddScoped<IRetentionHandler, AccountPurgeHandler>();
        builder.Services.AddScoped<IRetentionHandler, AccountExpiryHandler>();
        builder.Services.AddScoped<IRecordTrashStore, RecordTrashStore>();
        builder.Services.AddScoped<IFolderTrashStore, FolderTrashStore>();
        builder.Services.AddScoped<IValidator<DeleteRecordCommand>, DeleteRecordValidator>();
        builder.Services.AddScoped<IValidator<DeleteFolderCommand>, DeleteFolderValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<DeleteRecordCommand, DeleteRecordOutput>, DeleteRecordHandler>();
        builder.Services.AddScoped<ICommandHandlerAsync<DeleteFolderCommand, DeleteFolderOutput>, DeleteFolderHandler>();
        builder.Services.AddScoped<IRecordUpdateStore, RecordUpdateStore>();
        builder.Services.AddScoped<IValidator<UpdateRecordCommand>, UpdateRecordValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<UpdateRecordCommand, UpdateRecordOutput>, UpdateRecordHandler>();
        builder.Services.AddScoped<IQueryHandlerAsync<GetRecordQuery, RecordDetailsOutput>, GetRecordHandler>();
        builder.Services.AddSingleton<TrashListCursor>();
        builder.Services.AddScoped<IQueryHandlerAsync<ListTrashQuery, TrashListOutput>, ListTrashHandler>();
        builder.Services.AddSingleton<RecordListCursor>();
        builder.Services.AddScoped<IQueryHandlerAsync<ListRecordsQuery, RecordListOutput>, ListRecordsHandler>();
        builder.Services.AddScoped<IValidator<CreateRecordCommand>, CreateRecordValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<CreateRecordCommand, CreateRecordOutput>, CreateRecordHandler>();
        builder.Services.AddScoped<IProfileAccessStore, ProfileAccessStore>();
        builder.Services.AddScoped<IValidator<IssueProfileAccessChallengeCommand>, IssueProfileAccessChallengeValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<IssueProfileAccessChallengeCommand, IssueProfileAccessChallengeOutput>, IssueProfileAccessChallengeHandler>();
        builder.Services.AddScoped<IValidator<OpenProfileAccessCommand>, OpenProfileAccessValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<OpenProfileAccessCommand, OpenProfileAccessOutput>, OpenProfileAccessHandler>();
        builder.Services.AddScoped<IProfileAssociationStore, ProfileAssociationStore>();
        builder.Services.AddScoped<IValidator<SetProfileAssociationsCommand>, SetProfileAssociationsValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<SetProfileAssociationsCommand, SetProfileAssociationsOutput>, SetProfileAssociationsHandler>();

        builder.Services.AddScoped<IProfileTrashStore, ProfileTrashStore>();
        builder.Services.AddScoped<IValidator<DeleteProfileCommand>, DeleteProfileValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<DeleteProfileCommand, DeleteProfileOutput>, DeleteProfileHandler>();
        builder.Services.AddScoped<IProfileUpdateStore, ProfileUpdateStore>();
        builder.Services.AddScoped<IValidator<UpdateProfileCommand>, UpdateProfileValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<UpdateProfileCommand, UpdateProfileOutput>, UpdateProfileHandler>();
        builder.Services.AddScoped<IProfileReadStore, ProfileReadStore>();
        builder.Services.AddScoped<IQueryHandlerAsync<GetProfileQuery, ProfileDetailsOutput>, GetProfileHandler>();
        builder.Services.AddScoped<IProfileListStore, ProfileListStore>();
        builder.Services.AddSingleton<ProfileListCursor>();
        builder.Services.AddScoped<IQueryHandlerAsync<ListProfilesQuery, ProfileListOutput>, ListProfilesHandler>();
        builder.Services.AddScoped<IProfileCreateStore, ProfileCreateStore>();
        builder.Services.AddScoped<IValidator<CreateProfileCommand>, CreateProfileValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<CreateProfileCommand, CreateProfileOutput>, CreateProfileHandler>();
        builder.Services.AddScoped<IIdentityUpdateStore, IdentityUpdateStore>();
        builder.Services.AddScoped<IVaultProtectionStore, VaultProtectionStore>();
        builder.Services.AddScoped<IVaultProtectionChangeStore, VaultProtectionChangeStore>();
        builder.Services.AddScoped<IVaultRecoveryStore, VaultRecoveryStore>();
        builder.Services.AddScoped<IValidator<RecoverVaultCommand>, RecoverVaultValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<RecoverVaultCommand, RecoverVaultOutput>, RecoverVaultHandler>();
        builder.Services.AddScoped<IValidator<ChangeVaultProtectionCommand>, ChangeVaultProtectionValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<ChangeVaultProtectionCommand, ChangeVaultProtectionOutput>, ChangeVaultProtectionHandler>();
        builder.Services.AddScoped<IValidator<InitializeVaultCommand>, InitializeVaultValidator>();
        builder.Services.AddScoped<IValidator<IssueVaultChallengeCommand>, IssueVaultChallengeValidator>();
        builder.Services.AddScoped<IValidator<UnlockVaultCommand>, UnlockVaultValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<InitializeVaultCommand, VaultInitializationOutput>, InitializeVaultHandler>();
        builder.Services.AddScoped<ICommandHandlerAsync<IssueVaultChallengeCommand, VaultChallengeOutput>, IssueVaultChallengeHandler>();
        builder.Services.AddScoped<ICommandHandlerAsync<UnlockVaultCommand, VaultUnlockOutput>, UnlockVaultHandler>();
        builder.Services.AddScoped<IQueryHandlerAsync<GetVaultProtectionQuery, VaultProtectionOutput>, GetVaultProtectionHandler>();
        builder.Services.AddScoped<IValidator<UpdateIdentityCommand>, UpdateIdentityValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<UpdateIdentityCommand, UpdateIdentityOutput>, UpdateIdentityHandler>();
        builder.Services.AddScoped<IValidator<UpdateAccountCommand>, UpdateAccountValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<UpdateAccountCommand, UpdateAccountOutput>, UpdateAccountHandler>();
        builder.Services.AddScoped<IValidator<RegisterAccountCommand>, RegisterAccountValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<RegisterAccountCommand, RegisterAccountOutput>, RegisterAccountHandler>();
        builder.Services.AddScoped<IRegistrationStore, RegistrationStore>();
        builder.Services.AddScoped<IValidator<LoginCommand>, LoginValidator>();
        builder.Services.AddScoped<IValidator<VerifyChallengeCommand>, VerifyChallengeValidator>();
        builder.Services.AddScoped<ICommandHandlerAsync<LoginCommand, AuthenticationOutput>, AuthenticationHandler>();
        builder.Services.AddScoped<ICommandHandlerAsync<VerifyChallengeCommand, AuthenticationOutput>, AuthenticationHandler>();
        builder.Services.AddScoped<IAccountAuthenticationStore, AccountAuthenticationStore>();
        builder.Services.AddDbContextFactory<AppDbContext>(configuration => configuration.UseNpgsql(options.ConnectionString));
        builder.Services.AddHttpClient<IHeimdallClient, HeimdallClient>(client =>
            {
                client.BaseAddress = new Uri(options.HeimdallBaseUrl!);
                client.Timeout = TimeSpan.FromSeconds(10);
            })
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .RemoveAllLoggers();
        builder.Services.AddHttpClient<IHeimdallOperationalClient, HeimdallClient>(client =>
            {
                client.BaseAddress = new Uri(options.HeimdallBaseUrl!);
                client.Timeout = TimeSpan.FromSeconds(10);
            })
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .RemoveAllLoggers();
        builder.Services.AddHttpClient<IHeimdallApplicationClient, HeimdallApplicationClient>(client =>
            {
                client.BaseAddress = new Uri(options.HeimdallBaseUrl!);
                client.Timeout = TimeSpan.FromSeconds(10);
            })
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .RemoveAllLoggers();
        var ledger = new FileErasureLedger(options.ErasureLedgerPath!);
        builder.Services.AddSingleton<IErasureLedger>(ledger);
        builder.Services.AddScoped<IRetentionWorkStore, RetentionWorkStore>();
        builder.Services.AddScoped<IRetentionMaintenance, RetentionMaintenance>();
        builder.Services.AddScoped<ITerminalErasureStore, TerminalErasureStore>();
        builder.Services.AddScoped<IRetentionExecutor, RetentionExecutor>();
        builder.Services.AddScoped<RetentionRunner>();
        builder.Services.AddSingleton<RestoreTrafficGate>();
        builder.Services.AddScoped<OperationalHealthAuthorizer>();
        builder.Services.AddScoped<OperationalHealthProbe>();
        builder.Services.AddScoped<IDatabaseReadinessProbe, DatabaseReadinessProbe>();
        builder.Services.AddScoped<IRestoreAuthorizationVerifier, RestoreAuthorizationVerifier>();
        builder.Services.AddScoped<IRestoreReconciler, RestoreReconciler>();
        builder.Services.AddHostedService<RetentionWorker>();
        builder.Services.AddCerberusContracts();

        var application = builder.Build();
        application.UseMiddleware<NoStoreMiddleware>();
        application.UseMiddleware<SafeFailureMiddleware>();
        application.UseMiddleware<RequestLimitMiddleware>(options.MaxRequestBytes);
        application.UseRouting();
        if (options.RestoreRequired == true)
        {
            application.UseMiddleware<RestoreBarrierMiddleware>();
        }

        application.UseMiddleware<ProtectedEndpointMiddleware>();
        application.UseMiddleware<VaultProofBodyMiddleware>();
        application.MapControllers();
        return application;
    }
}
