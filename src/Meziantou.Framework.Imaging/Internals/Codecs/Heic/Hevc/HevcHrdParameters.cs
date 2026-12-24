using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The parameters of the hypothetical reference decoder (Rec. ITU-T H.265, clauses E.2.2 "HRD parameters syntax" and E.2.3
/// "Sub-layer HRD parameters syntax"). They describe the timing of a conforming decoder and do not take part in the
/// decoding of the samples: the syntax is read to reach the syntax elements that follow it, and its values are validated
/// and not kept.
/// </summary>
internal static class HevcHrdParameters
{
    /// <summary>Reads the syntax structure <c>hrd_parameters( commonInfPresentFlag, maxNumSubLayersMinus1 )</c>.</summary>
    /// <param name="reader">The reader.</param>
    /// <param name="previous">
    /// The common flags of the previous structure when <c>commonInfPresentFlag</c> is 0: the structure does not have the
    /// parameters that are common to the sub-layers, and the ones of the previous structure apply. Otherwise,
    /// <see langword="null"/>.
    /// </param>
    /// <param name="maxNumSubLayersMinus1">The number of sub-layers minus 1.</param>
    /// <returns>The flags of the common parameters that apply to the structure.</returns>
    public static CommonFlags Skip(ref HevcBitReader reader, CommonFlags? previous, int maxNumSubLayersMinus1)
    {
        var (nalHrdParametersPresentFlag, vclHrdParametersPresentFlag, subPicHrdParamsPresentFlag) = previous.GetValueOrDefault();
        if (previous is null)
        {
            nalHrdParametersPresentFlag = reader.ReadFlag();
            vclHrdParametersPresentFlag = reader.ReadFlag();
            if (nalHrdParametersPresentFlag || vclHrdParametersPresentFlag)
            {
                subPicHrdParamsPresentFlag = reader.ReadFlag();
                if (subPicHrdParamsPresentFlag)
                {
                    // tick_divisor_minus2, du_cpb_removal_delay_increment_length_minus1,
                    // sub_pic_cpb_params_in_pic_timing_sei_flag, dpb_output_delay_du_length_minus1
                    reader.Skip(8 + 5 + 1 + 5);
                }

                // bit_rate_scale, cpb_size_scale
                reader.Skip(4 + 4);
                if (subPicHrdParamsPresentFlag)
                {
                    // cpb_size_du_scale
                    reader.Skip(4);
                }

                // initial_cpb_removal_delay_length_minus1, au_cpb_removal_delay_length_minus1,
                // dpb_output_delay_length_minus1
                reader.Skip(5 + 5 + 5);
            }
        }

        for (var i = 0; i <= maxNumSubLayersMinus1; i++)
        {
            var fixedPicRateGeneralFlag = reader.ReadFlag();
            var fixedPicRateWithinCvsFlag = fixedPicRateGeneralFlag || reader.ReadFlag();
            var lowDelayHrdFlag = false;
            if (fixedPicRateWithinCvsFlag)
            {
                reader.ReadUE(2047, "elemental_duration_in_tc_minus1");
            }
            else
            {
                lowDelayHrdFlag = reader.ReadFlag();
            }

            var cpbCntMinus1 = lowDelayHrdFlag ? 0 : reader.ReadUE(31, "cpb_cnt_minus1");
            if (nalHrdParametersPresentFlag)
            {
                SkipSubLayerHrdParameters(ref reader, cpbCntMinus1 + 1, subPicHrdParamsPresentFlag);
            }

            if (vclHrdParametersPresentFlag)
            {
                SkipSubLayerHrdParameters(ref reader, cpbCntMinus1 + 1, subPicHrdParamsPresentFlag);
            }
        }

        return new CommonFlags(nalHrdParametersPresentFlag, vclHrdParametersPresentFlag, subPicHrdParamsPresentFlag);
    }

    // sub_layer_hrd_parameters( subLayerId )
    private static void SkipSubLayerHrdParameters(ref HevcBitReader reader, int cpbCnt, bool subPicHrdParamsPresentFlag)
    {
        for (var i = 0; i < cpbCnt; i++)
        {
            // bit_rate_value_minus1, cpb_size_value_minus1
            reader.ReadUE();
            reader.ReadUE();
            if (subPicHrdParamsPresentFlag)
            {
                // cpb_size_du_value_minus1, bit_rate_du_value_minus1
                reader.ReadUE();
                reader.ReadUE();
            }

            // cbr_flag
            reader.Skip(1);
        }
    }

    /// <summary>The flags of the parameters that are common to the sub-layers, on which the syntax of each sub-layer depends.</summary>
    /// <param name="NalHrdParametersPresentFlag"><c>nal_hrd_parameters_present_flag</c>.</param>
    /// <param name="VclHrdParametersPresentFlag"><c>vcl_hrd_parameters_present_flag</c>.</param>
    /// <param name="SubPicHrdParamsPresentFlag"><c>sub_pic_hrd_params_present_flag</c>.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct CommonFlags(bool NalHrdParametersPresentFlag, bool VclHrdParametersPresentFlag, bool SubPicHrdParamsPresentFlag);
}
