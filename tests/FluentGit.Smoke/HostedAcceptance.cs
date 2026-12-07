using System.Diagnostics;
using System.Net;
using System.Text;
using FluentGit.Core;

internal static class HostedAcceptance
{
    internal static async Task RunAsync(string scratch)
    {
        var lab = HostedProject.Parse("git@gitlab.com:company/team/app.git")!;
        var bb = HostedProject.Parse("ssh://git@altssh.bitbucket.org:443/space/app.git")!;
        var az = HostedProject.Parse("git@ssh.dev.azure.com:v3/acme/Team%20One/App")!;
        Check(lab.WebAddress == "https://gitlab.com/company/team/app" && lab.UseSsh &&
            bb.WebAddress == "https://bitbucket.org/space/app" && az.WebAddress == "https://dev.azure.com/acme/Team%20One/_git/App" &&
            HostedProject.Parse("https://acme.visualstudio.com/DefaultCollection/Team%20One/_git/App")?.WebAddress == az.WebAddress,
            "canonical SSH, alternate SSH and Azure legacy remotes");
        Check(HostedProject.Parse("https://gitlab.com.attacker.invalid/space/repo") is null &&
            HostedProject.Parse("https://token:secret@gitlab.com/space/repo") is null &&
            HostedProject.Parse("https://git.private.invalid/team/repo", true)?.CredentialScope == "https://git.private.invalid/team", "exact-host scoping and explicit self-managed GitLab");

        var fixture = Directory.CreateDirectory(Path.Combine(scratch, "托管工作流")).FullName;
        var repo = await GitRepository.InitAsync(Path.Combine(fixture, "client"));
        await File.WriteAllTextAsync(Path.Combine(repo.Root, "readme"), "fixture");
        await repo.StageAsync(["readme"]); await repo.CommitAsync("head");
        var hash = (await repo.HistoryAsync("HEAD"))[0].Hash;
        var local = Path.Combine(fixture, "bare.git");
        await Git(fixture, "init", "--bare", local);
        await Git(repo.Root, "push", local, "HEAD:refs/merge-requests/17/head", "HEAD:refs/heads/feature");
        await repo.AddRemoteAsync("lab", lab.WebAddress + ".git");
        await repo.AddRemoteAsync("bucket", bb.WebAddress + ".git");
        await repo.AddRemoteAsync("azure", az.WebAddress);
        var forkUrl = "https://bitbucket.org/contributor/app.git";
        foreach (var url in new[] { lab.WebAddress + ".git", forkUrl, az.WebAddress })
            await Git(repo.Root, "config", "--add", "url." + new Uri(local).AbsoluteUri + ".insteadOf", url);
        var hostedLab = await repo.HostedProjectAsync("lab");
        var hostedBucket = await repo.HostedProjectAsync("bucket");
        var hostedAzure = await repo.HostedProjectAsync("azure");
        Check(hostedLab?.WebAddress == lab.WebAddress && hostedBucket?.WebAddress == bb.WebAddress && hostedAzure?.WebAddress == az.WebAddress,
            "remote identities preserved through fixture Git URL rewrites");
        var labJson = """[{"iid":17,"title":"merge","author":{"username":"Kim"},"source_branch":"feature","target_branch":"main","sha":"HASH"}]""".Replace("HASH", hash);
        var bbJson = """{"values":[{"id":22,"title":"fix","author":{"display_name":"Jo"},"source":{"branch":{"name":"feature"},"repository":{"full_name":"contributor/app"},"commit":{"hash":"HASH"}},"destination":{"branch":{"name":"main"}}}],"next":"https://api.bitbucket.org/2.0/repositories/space/app/pullrequests?page=2"}""".Replace("HASH", hash);
        var azJson = """{"value":[{"pullRequestId":11,"title":"review","createdBy":{"displayName":"Mo"},"sourceRefName":"refs/heads/feature","targetRefName":"refs/heads/main","lastMergeSourceCommit":{"commitId":"HASH"}}]}""".Replace("HASH", hash);
        const string fake = "synthetic-test-value";
        using var transport = new HttpClient(new Handler(req =>
        {
            var uri = req.RequestUri!;
            if (uri.Host == "gitlab.com")
            {
                Check(uri.AbsolutePath.Contains("company%2Fteam%2Fapp", StringComparison.OrdinalIgnoreCase) &&
                    req.Headers.GetValues("PRIVATE-TOKEN").Single() == fake, "GitLab MR route, nested namespace and PAT header");
                var response = Json(labJson); response.Headers.Add("X-Next-Page", "2"); return response;
            }
            if (uri.Host == "api.bitbucket.org")
            {
                Check(req.Headers.Authorization?.Scheme == "Basic" && Encoding.UTF8.GetString(Convert.FromBase64String(req.Headers.Authorization.Parameter!)) ==
                    "test@example.invalid:" + fake, "Bitbucket workspace and email/API-token authentication");
                return Json(uri.Query.Contains("page=2") ? """{"values":[]}""" : bbJson);
            }
            if (uri.AbsolutePath.EndsWith("/repositories/App", StringComparison.Ordinal))
                return Json("""{"id":"1c3047ee-6d92-4f99-ab49-408ee4d7f8b9"}""");
            Check(uri.IdnHost == "dev.azure.com" && uri.PathAndQuery.Contains("/acme/Team%20One/_apis/git/repositories/1c3047ee-6d92-4f99-ab49-408ee4d7f8b9/pullrequests") &&
                req.Headers.Authorization?.Scheme == "Basic", "Azure project route and PAT authentication");
            return Json(azJson);
        }));
        var api = new HostedRequests(transport);
        var secret = new HostedApiCredential("test@example.invalid", fake);
        var labPage = await api.PageAsync(hostedLab!, secret);
        var bbPage = await api.PageAsync(hostedBucket!, secret);
        var azPage = await api.PageAsync(hostedAzure!, secret);
        Check(labPage.Next?.Query.Contains("page=2") == true && (await api.PageAsync(hostedBucket!, secret, bbPage.Next)).Items.Count == 0 &&
            labPage.Items[0].Number == 17 && bbPage.Items[0].Fork?.WebAddress == "https://bitbucket.org/contributor/app" &&
            azPage.Items[0].Source == "feature" && azPage.Items[0].Project.RequestUrl(11).AbsoluteUri.EndsWith("/pullrequest/11"),
            "provider JSON, source fork, pagination and request URLs");
        await Reject(() => api.PageAsync(hostedBucket!, secret, new Uri("https://other.invalid/steal")));
        using var malicious = new HttpClient(new Handler(_ => Json("""{"values":[],"next":"https://attacker.invalid/next"}""")));
        await Reject(() => new HostedRequests(malicious).PageAsync(hostedBucket!, secret));
        using var denied = new HttpClient(new Handler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)));
        await Reject(() => new HostedRequests(denied).PageAsync(hostedLab!, secret));
        using var anon = new HttpClient(new Handler(req =>
        {
            Check(req.Headers.Authorization is null && !req.Headers.Contains("PRIVATE-TOKEN"), "public listing sends no credential");
            return Json("[]");
        }));
        await new HostedRequests(anon).PageAsync(hostedLab!);
        foreach (var (remote, request, target) in new[] { ("lab", labPage.Items[0], "lab-mr"), ("bucket", bbPage.Items[0], "bucket-pr"), ("azure", azPage.Items[0], "azure-pr") })
        {
            await repo.FetchHostedRequestAsync(remote, request, target);
            Check((await repo.SnapshotAsync()).Branches.Any(b => b.Name == target && b.Hash == hash), "fetch verified " + remote + " head into a new branch");
            await Reject(() => repo.FetchHostedRequestAsync(remote, request, target));
        }
        await Reject(() => repo.FetchHostedRequestAsync("azure", labPage.Items[0], "wrong-host"));
        await Reject(() => repo.FetchHostedRequestAsync("lab", labPage.Items[0] with { HeadHash = new string('f', 40) }, "moved"));
        Check((await Git(repo.Root, "for-each-ref", "--format=%(refname)", "refs/fluentgit/requests")).Length == 0 &&
            !(await repo.SnapshotAsync()).Branches.Any(b => b.Name is "wrong-host" or "moved"), "mismatched remote or changed tip leaves no new refs");
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }
    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    private static async Task Reject(Func<Task> action)
    {
        try { await action(); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Hosted request should have been rejected.");
    }
    private static async Task<string> Git(string cwd, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = cwd, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var p = Process.Start(start)!;
        var stdout = p.StandardOutput.ReadToEndAsync(); var stderr = p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync(); await Task.WhenAll(stdout, stderr);
        if (p.ExitCode != 0) throw new Exception(stderr.Result);
        return stdout.Result.Trim();
    }
    private static void Check(bool result, string title)
    {
        if (!result) throw new Exception("FAIL " + title);
        Console.WriteLine("PASS " + title);
    }
}

