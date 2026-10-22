using TNDBackup.Core.Robocopy;

namespace TNDBackup.Core.Tests;

public class RobocopyExitCodeTests
{
    [Theory] [InlineData(0, true)] [InlineData(3, true)] [InlineData(7, true)] [InlineData(8, false)] [InlineData(16, false)]
    public void IsSuccess(int code, bool expected) => Assert.Equal(expected, RobocopyExitCode.IsSuccess(code));

    [Fact] public void IsSuccess_NegativeIsFailure() => Assert.False(RobocopyExitCode.IsSuccess(-1));
}
