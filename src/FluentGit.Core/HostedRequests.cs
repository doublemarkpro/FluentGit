using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace FluentGit.Core;

public sealed class HostedRequests
{
    private static readonly HttpClient Default = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(25) };
    private readonly HttpClient _client;
    public HostedRequests(HttpClient? client = null) => _client = client ?? Default;

    public async Task<HostedRequestPage> PageAsync(HostedProject project, HostedApiCredential? credential = null,
        Uri? page = null, CancellationToken token = default)
    {
        Guid? azureId = null;
        if (project.Service == HostingService.AzureDevOps)
        {
            if (!Guid.TryParse(project.Segments[2], out var repoId))
            {
                using var metadata = await RequestAsync(project, project.AzureMetadataUrl, credential, token).ConfigureAwait(false);
                await using var data = await metadata.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                using var repo = await JsonDocument.ParseAsync(data, cancellationToken: token).ConfigureAwait(false);
                repoId = repo.RootElement.GetProperty("id").GetGuid();
            }
            azureId = repoId;
        }
        var first = project.ListUrl(azureId: azureId);
        var url = page ?? first;
        if (!ValidPage(first, url)) throw new InvalidOperationException(L.Text("分页地址与所选仓库的 API 不匹配。"));
        using var response = await RequestAsync(project, url, credential, token).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
        var root = json.RootElement;
        var array = project.Service switch { HostingService.Bitbucket => root.GetProperty("values"), HostingService.AzureDevOps => root.GetProperty("value"), _ => root };
        var rows = array.EnumerateArray().Select(item => ParseItem(project, item)).ToArray();
        Uri? next = null;
        if (project.Service == HostingService.Bitbucket && Text(root, "next") is { Length: > 0 } link)
        {
            if (!Uri.TryCreate(link, UriKind.Absolute, out next) || !ValidPage(first, next)) throw new InvalidOperationException(L.Text("Bitbucket 返回了无效的分页地址。"));
        }
        else if (project.Service == HostingService.GitLab && response.Headers.TryGetValues("X-Next-Page", out var pages) &&
            int.TryParse(pages.FirstOrDefault(), out int pageNumber) && pageNumber > 0) next = project.ListUrl(pageNumber);
        else if (project.Service == HostingService.AzureDevOps && rows.Length == 100)
        {
            var skip = System.Web.HttpUtility.ParseQueryString(url.Query)["$skip"];
            if (int.TryParse(skip, out int amount)) next = project.ListUrl(amount / 100 + 2, azureId);
        }
        return new(rows, next);
    }

    private async Task<HttpResponseMessage> RequestAsync(HostedProject project, Uri url, HostedApiCredential? credential, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd("application/json"); request.Headers.UserAgent.ParseAdd("FluentGit/1.0");
        if (credential is not null)
        {
            if (credential.Token.Any(char.IsControl)) throw new ArgumentException(L.Text("访问令牌含无效字符，请重新设置。"));
            if (project.Service == HostingService.GitLab) request.Headers.Add("PRIVATE-TOKEN", credential.Token);
            else if (project.Service == HostingService.Bitbucket && credential.Login.Length == 0) request.Headers.Authorization = new("Bearer", credential.Token);
            else request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes((project.Service == HostingService.Bitbucket ? credential.Login : "") + ":" + credential.Token)));
        }
        var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (response.IsSuccessStatusCode && response.Content.Headers.ContentType?.MediaType?.Contains("html", StringComparison.OrdinalIgnoreCase) != true) return response;
        using (response)
        {
            var message = (int)response.StatusCode is 401 or 403 or 404 || response.IsSuccessStatusCode
                ? L.Text(" 请检查仓库地址及托管账户的读取权限。") : "";
            throw new InvalidOperationException(L.Format($"{project.DisplayName} 返回 HTTP {(int)response.StatusCode}。") + message);
        }
    }

    private static bool ValidPage(Uri expected, Uri url) => url.IsAbsoluteUri && url.UserInfo.Length == 0 && url.Fragment.Length == 0 &&
        url.Scheme == expected.Scheme && url.IdnHost == expected.IdnHost && url.Port == expected.Port && url.AbsolutePath == expected.AbsolutePath;

    private static HostedRequest ParseItem(HostedProject project, JsonElement p)
    {
        var title = Text(p, "title");
        if (project.Service == HostingService.GitLab)
            return new(project, Id(p, "iid"), title, Text(p, "author", "username"), Text(p, "source_branch"), Text(p, "target_branch"), Text(p, "sha"), null, true);
        if (project.Service == HostingService.Bitbucket)
        {
            var fullName = Text(p, "source", "repository", "full_name");
            var fork = HostedProject.Parse("https://bitbucket.org/" + fullName);
            var src = Text(p, "source", "branch", "name");
            return new(project, Id(p, "id"), title, Text(p, "author", "display_name"), src, Text(p, "destination", "branch", "name"),
                Text(p, "source", "commit", "hash"), fork, fork is { Service: HostingService.Bitbucket } && src.Length > 0);
        }
        var hasFork = p.TryGetProperty("forkSource", out var source) && source.ValueKind == JsonValueKind.Object;
        var forkProject = hasFork ? HostedProject.Parse(Text(source, "repository", "remoteUrl")) : null;
        if (hasFork && forkProject is null && Text(source, "repository", "project", "name") is { Length: > 0 } forkTeam &&
            Text(source, "repository", "name") is { Length: > 0 } forkName)
            forkProject = HostedProject.Parse($"{project.Origin}/{Uri.EscapeDataString(project.Segments[0])}/{Uri.EscapeDataString(forkTeam)}/_git/{Uri.EscapeDataString(forkName)}");
        var sourceRef = hasFork && Text(source, "name") is { Length: > 0 } forkRef ? forkRef : Text(p, "sourceRefName");
        return new(project, Id(p, "pullRequestId"), title, Text(p, "createdBy", "displayName"), Branch(sourceRef), Branch(Text(p, "targetRefName")),
            Text(p, "lastMergeSourceCommit", "commitId"), forkProject, sourceRef.StartsWith("refs/heads/", StringComparison.Ordinal) &&
            (!hasFork || forkProject is { Service: HostingService.AzureDevOps }));
    }
    private static int Id(JsonElement e, string key)
    {
        var id = e.GetProperty(key).GetInt32();
        return id > 0 ? id : throw new InvalidDataException(L.Text("服务返回了无效的请求编号。"));
    }
    private static string Branch(string full) => full.StartsWith("refs/heads/", StringComparison.Ordinal) ? full["refs/heads/".Length..] : full;
    private static string Text(JsonElement element, params string[] keys)
    {
        foreach (var key in keys) if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(key, out element)) return "";
        return element.ValueKind == JsonValueKind.String ? element.GetString() ?? "" : "";
    }
}
