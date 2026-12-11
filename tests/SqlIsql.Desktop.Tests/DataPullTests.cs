using Shouldly;
using Xunit;

namespace SqlIsql.Desktop.Tests;

public class DataPullTests
{
    [Fact]
    public void Pids_are_split_on_any_separator_and_deduplicated()
    {
        DataPullRunner.ParsePids("1001, 1002;1003\r\n1001\t 1004").ShouldBe(["1001", "1002", "1003", "1004"]);
    }

    [Fact]
    public void Pids_are_trimmed_and_padded_to_four_digits()
    {
        DataPullRunner.ParsePids(" 12 , 1234\r\n5;0012").ShouldBe(["0012", "1234", "0005"]);
    }

    [Fact]
    public void File_name_is_PID_plus_store_pid_plus_description_with_a_number_for_extra_result_sets()
    {
        DataPullRunner.FileName("1234", "Sales pull", 1).ShouldBe("PID1234_Sales pull.csv");
        DataPullRunner.FileName("1234", "Sales pull.csv", 2).ShouldBe("PID1234_Sales pull_2.csv");
        DataPullRunner.FileName("1234", "a/b:c", 1).ShouldBe("PID1234_a_b_c.csv");
    }
}
