namespace FluentGit.Core;

public enum HostingService { GitLab, Bitbucket, AzureDevOps }

public sealed class HostedProject
{
    public HostingService Service { get; }
    public string Origin { get; }
    public IReadOnlyList<string> Segments { get; }
    public bool UseSsh { get; }
    public string DisplayName => Service switch { HostingService.Bitbucket => "Bitbucket Cloud", HostingService.AzureDevOps => "Azure DevOps", _ => "GitLab" };
    internal string EscapedPath => string.Join("/", Segments.Select(Uri.EscapeDataString));
    public string WebAddress => Service == HostingService.AzureDevOps ? $"{Origin}/{Escape(0)}/{Escape(1)}/_git/{Escape(2)}" : $"{Origin}/{EscapedPath}";
    public string CredentialScope => $"{Origin}/{Escape(0)}";
    private string Escape(int i) => Uri.EscapeDataString(Segments[i]);

    private HostedProject(HostingService service, string origin, string[] path, bool ssh)
        => (Service, Origin, Segments, UseSsh) = (service, origin, Array.AsReadOnly(path), ssh);

    public static HostedProject? Parse(string address, bool customGitLab = false)
    {
        var input = address.Trim();
        var split = input.IndexOf(':'); var user = input.IndexOf('@');
        if (!input.Contains("://", StringComparison.Ordinal) && user > 0 && split > user + 1)
            input = "ssh://" + input[..split] + "/" + input[(split + 1)..];
        if (!Uri.TryCreate(input, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "ssh") ||
            uri.UserInfo.Contains(':') || uri.Query.Length > 0 || uri.Fragment.Length > 0) return null;
        var path = uri.AbsolutePath.Trim('/').Split('/').Select(Uri.UnescapeDataString).ToArray();
        if (path.Length < 2 || path.Any(UnsafeSegment)) return null;
        var host = uri.IdnHost.ToLowerInvariant();
        var ssh = uri.Scheme == "ssh";
        var standardPort = uri.IsDefaultPort || (ssh && uri.Port is -1 or 22 or 443);
        if (standardPort && (host == "dev.azure.com" || host == "ssh.dev.azure.com" || host == "vs-ssh.visualstudio.com" || host.EndsWith(".visualstudio.com", StringComparison.Ordinal)))
        {
            string[] parsed;
            if ((host is "ssh.dev.azure.com" or "vs-ssh.visualstudio.com") && path is ["v3", _, _, _]) parsed = path[1..];
            else if (host == "dev.azure.com" && path is [_, _, "_git", _]) parsed = [path[0], path[1], path[3]];
            else if (host == "dev.azure.com" && path is [_, "_git", _]) parsed = [path[0], path[2], path[2]];
            else if (host.EndsWith(".visualstudio.com", StringComparison.Ordinal) && path is [.., "_git", _])
            {
                if (path.Length == 4 && path[0] == "DefaultCollection") path = path[1..];
                if (path.Length == 2) path = [path[1], "_git", path[1]];
                if (path.Length != 3) return null;
                parsed = [host[..^".visualstudio.com".Length], path[0], path[2]];
            }
            else return null;
            return new(HostingService.AzureDevOps, "https://dev.azure.com", parsed, ssh);
        }
        if (path[^1].EndsWith(".git", StringComparison.OrdinalIgnoreCase)) path[^1] = path[^1][..^4];
        if (UnsafeSegment(path[^1])) return null;
        if (standardPort && (host is "bitbucket.org" or "altssh.bitbucket.org") && path.Length == 2)
            return new(HostingService.Bitbucket, "https://bitbucket.org", path, ssh);
        if (standardPort && (host is "gitlab.com" or "altssh.gitlab.com")) return new(HostingService.GitLab, "https://gitlab.com", path, ssh);
        if (!customGitLab || host is "github.com" or "bitbucket.org" or "dev.azure.com") return null;
        var origin = new UriBuilder("https", host, !ssh && !uri.IsDefaultPort ? uri.Port : -1).Uri.GetLeftPart(UriPartial.Authority);
        return new(HostingService.GitLab, origin, path, ssh);
    }

    private static bool UnsafeSegment(string segment) => string.IsNullOrWhiteSpace(segment) || segment is "." or ".." ||
        segment.Any(c => char.IsControl(c) || c is '/' or '\\' or '?' or '#');

    internal Uri AzureMetadataUrl => new($"{Origin}/{Escape(0)}/{Escape(1)}/_apis/git/repositories/{Escape(2)}?api-version=7.1");
    internal Uri ListUrl(int page = 1, Guid? azureId = null) => new(Service switch
    {
        HostingService.GitLab => $"{Origin}/api/v4/projects/{Uri.EscapeDataString(string.Join("/", Segments))}/merge_requests?state=opened&scope=all&per_page=100&page={page}",
        HostingService.Bitbucket => $"https://api.bitbucket.org/2.0/repositories/{EscapedPath}/pullrequests?state=OPEN&pagelen=25",
        _ => $"{Origin}/{Escape(0)}/{Escape(1)}/_apis/git/repositories/{azureId:D}/pullrequests?searchCriteria.status=active&$top=100&$skip={(page - 1) * 100}&api-version=7.1"
    });

    public Uri RequestUrl(int id) => new(WebAddress + (Service switch
        { HostingService.GitLab => "/-/merge_requests/", HostingService.Bitbucket => "/pull-requests/", _ => "/pullrequest/" }) + id);

    internal string GitSource(bool ssh) => !ssh ? WebAddress + (Service == HostingService.AzureDevOps ? "" : ".git")
        : Service == HostingService.AzureDevOps ? "git@ssh.dev.azure.com:v3/" + EscapedPath : "git@" + new Uri(Origin).Host + ":" + EscapedPath + ".git";
}

public sealed class HostedApiCredential(string login, string token)
{
    public string Login { get; } = login;
    public string Token { get; } = token;
}

public sealed record HostedRequest(HostedProject Project, int Number, string Title, string Author, string Source, string Target,
    string HeadHash, HostedProject? Fork, bool SourceAvailable)
{
    public override string ToString() => $"#{Number}  {Title}  ·  {Author}";
}
public sealed record HostedRequestPage(IReadOnlyList<HostedRequest> Items, Uri? Next);
