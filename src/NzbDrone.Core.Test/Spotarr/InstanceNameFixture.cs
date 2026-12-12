using FluentAssertions;
using FluentValidation;
using Microsoft.Extensions.Options;
using NUnit.Framework;
using NzbDrone.Common.Options;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Core.Validation;

namespace NzbDrone.Core.Test.Spotarr
{
    public class InstanceNameFixture : CoreTest<ConfigFileProvider>
    {
        [TestCase("Spotarr")]
        [TestCase("My spotarr")]
        [TestCase("Lidarr")]
        [TestCase("My Lidarr")]
        public void should_preserve_instance_name_for_titles_and_authentication_cookies(string name)
        {
            WithTempAsAppPath();
            Mocker.SetConstant<IOptions<AppOptions>>(Options.Create(new AppOptions { InstanceName = name }));
            Subject.InstanceName.Should().Be(name);
        }

        [TestCase("Spotarr", true)]
        [TestCase("My spotarr", true)]
        [TestCase("Lidarr", true)]
        [TestCase("Other", false)]
        public void should_accept_the_fork_name_in_host_settings(string name, bool valid)
        {
            var validator = new InlineValidator<AppOptions>();
            validator.RuleFor(options => options.InstanceName).ContainsLidarr();
            validator.Validate(new AppOptions { InstanceName = name }).IsValid.Should().Be(valid);
        }
    }
}
