using System;
#if GENESYS
using Vitech.Genesys.Client;
using Vitech.Genesys.Common;
#endif

namespace Pentateuch.ModelToCode
{
    /// <summary>
    /// Model to code, step 1 (unfinished): log in to the local GENESYS repository,
    /// open a project, and walk the structure model of one function, the branches
    /// and constructs behind its FFBD, EFFBD and activity diagram. Started from
    /// Vitech's StructureTraversalSample. Usage: Pentateuch.ModelToCode ["project
    /// name"] ["function name"]
    /// </summary>
    internal static class Program
    {
        private const string DefaultProject = "SAMPLE: Fast Food";
        private const string DefaultFunction = "Operate FF Restaurant";

        private static int Main(string[] args)
        {
            string projectName = args.Length > 0 ? args[0] : DefaultProject;
            string functionName = args.Length > 1 ? args[1] : DefaultFunction;

#if GENESYS
            // GENESYS's default account. TODO: take these from the command line or the environment.
            string userName = "Administrator";
            string password = "admin";

            Console.WriteLine("Loading model...");

            // The client caches data as it is pulled from the service.
            using (ClientModel client = new ClientModel())
            {
                RepositoryConfiguration repositoryConfiguration = client.GetKnownRepositories().LocalRepository;
                var credentials = new GenesysClientCredentials(userName, password, AuthenticationType.GENESYS);

                try
                {
                    repositoryConfiguration.Login(credentials);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("An error occurred during the login process: " + ex.Message);
                    return 1;
                }

                var repository = repositoryConfiguration.GetRepository();
                var project = repository.GetProject(projectName);
                if (project == null)
                {
                    Console.Error.WriteLine(string.Format("No project named \"{0}\".", projectName));
                    return 1;
                }

                // Only subclasses of ProcessingUnit have a structure.
                var entity = project.GetEntity(functionName, EntityDefinitionConstants.Function);
                if (entity == null)
                {
                    Console.Error.WriteLine(string.Format("No function named \"{0}\" in \"{1}\".", functionName, projectName));
                    return 1;
                }

                // Structure items accept an IStructureItemVisitor, implemented by StructureItemExporter.
                var text = StructureItemExporter.Describe(entity);
                if (text == null)
                {
                    Console.Error.WriteLine(string.Format("Entity \"{0}\" does not contain a structure model. Only ProcessingUnits have structures.", entity.Name));
                    return 1;
                }
                Console.Write(text);

                // TODO (next steps of model to code): build a Pentateuch.Absyn BehaviourModel from
                // these items instead of printing them, then hand it to the translator's code generator.
                return 0;
            }
#else
            Console.Error.WriteLine("Built without the GENESYS Client API, so no model can be read.");
            Console.Error.WriteLine("Rebuild with /p:GenesysInstallDir=\"<GENESYS install folder>\".");
            Console.Error.WriteLine(string.Format("(Asked for \"{0}\" in \"{1}\".)", functionName, projectName));
            return 2;
#endif
        }
    }
}
