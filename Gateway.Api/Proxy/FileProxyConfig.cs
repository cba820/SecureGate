namespace Gateway.Api.Proxy;

/// <summary>
/// Consultas sobre las rutas y clusters estáticos de <c>reverseproxy.json</c>.
/// YARP valida juntas la configuración del archivo y la de la base de datos, así que un
/// mismo RouteId o ClusterId en ambas hace que rechace la configuración de la base completa.
/// Los endpoints de administración lo usan para no permitir ese choque.
/// </summary>
public static class FileProxyConfig {
    public const string SectionName = "ReverseProxy";

    // Las claves de IConfiguration no distinguen mayúsculas, igual que los IDs de YARP.
    public static bool HasRoute(IConfiguration config, string routeId) =>
        config.GetSection($"{SectionName}:Routes:{routeId}").Exists();

    public static bool HasCluster(IConfiguration config, string clusterId) =>
        config.GetSection($"{SectionName}:Clusters:{clusterId}").Exists();
}
