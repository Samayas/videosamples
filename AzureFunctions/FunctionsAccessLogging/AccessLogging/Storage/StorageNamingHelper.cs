using System;
using System.Text.RegularExpressions;
using System.Threading;

namespace Function.AccessLogging.Storage
{
    public static class StorageNamingHelper
    {
        public static string CheckAndRepairContainerNamingRules(string requestedContainerName)
        {
            bool validContainerName = requestedContainerName.Length > 0;

            for (int count = 0; count < requestedContainerName.Length; ++count)
            {
                char chr = requestedContainerName[count];
                if ((chr >= 'A') && (chr <= 'Z'))
                {
                    continue;
                }

                if ((chr >= 'a') && (chr <= 'z'))
                {
                    continue;
                }

                if ((chr >= '0') && (chr <= '9'))
                {
                    continue;
                }

                if ((chr == '_') || (chr == '-') || (chr == '.'))
                {
                    continue;
                }

                validContainerName = false;

                break;
            }

            if (validContainerName == true)
            {
                return requestedContainerName;
            }

            string validContainerPattern = "^[a-z0-9](?!.*--)[a-z0-9-]{1,61}[a-z0-9]$";

            string loweredRequestedContainerName = requestedContainerName.ToLower(Thread.CurrentThread.CurrentCulture);
            if (Regex.Match(loweredRequestedContainerName, validContainerPattern).Success == true)
            {
                // Valid name okay to lower and use
                return loweredRequestedContainerName;
            }

            string trimLeadingPattern = "^.*?(?=[a-zA-Z0-9])";
            string trimTrailingPattern = "(?<=[a-zA-Z0-9]).*?";
            string trimForbiddenCharactersPattern = "[^a-zA-Z0-9-]";
            string trimExtraHyphensPattern = "-+";

            string pass1 = Regex.Replace(requestedContainerName, trimForbiddenCharactersPattern, String.Empty, RegexOptions.None);
            string pass2 = Regex.Replace(pass1, trimTrailingPattern, String.Empty, RegexOptions.RightToLeft);
            string pass3 = Regex.Replace(pass2, trimLeadingPattern, String.Empty, RegexOptions.None);
            string pass4 = Regex.Replace(pass3, trimExtraHyphensPattern, "-", RegexOptions.None);
            string loweredCleanedContainerName = pass4.ToLower(Thread.CurrentThread.CurrentCulture);

            if (Regex.Match(loweredCleanedContainerName, validContainerPattern).Success == true)
            {
                return loweredCleanedContainerName;
            }

            return "defaultlog";
        }
        public static string CheckAndRepairBlobNamingRules(string blobName)
        {
            if (blobName.Length > 1024)
            {
                return blobName.Substring(0, 1024);
            }

            return blobName;
        }
    }
}
